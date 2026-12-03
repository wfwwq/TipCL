// Anvil .mca 区域文件读写（Node 内置模块，无第三方依赖）。
//
// 布局（与 src/TipCL.Core/Launcher/Rollback/Anvil/RegionFile.cs 一致）：
//   前 4 KiB：1024 个位置项，每项 3 字节大端扇区偏移 + 1 字节扇区数；
//   接着 4 KiB：1024 个 int32 大端时间戳（Unix 秒）；
//   扇区固定 4096 字节。
//   区块负载 = int32 大端长度（含后面的压缩类型字节）+ 1 字节压缩类型 + 数据。
//   压缩类型低 7 位：1=gzip、2=zlib、3=未压缩、4=LZ4；
//   0x80 置位表示数据外置在 c.<chunkX>.<chunkZ>.mcc（chunkX = regionX*32 + 局部 X）。

import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import { decompress as lz4Decompress } from './lz4.mjs';

export const SECTOR_SIZE = 4096;
const HEADER_SECTORS = 2;
const CHUNK_COUNT = 1024;

export const COMPRESSION = Object.freeze({ GZIP: 1, ZLIB: 2, NONE: 3, LZ4: 4 });

/** 从 r.<x>.<z>.mca 解析区域坐标；认不出返回 0,0。 */
export function parseRegionName(filePath) {
  const stem = path.basename(filePath, '.mca');
  const parts = stem.split('.');
  if (parts.length === 3 && parts[0] === 'r') {
    const x = Number.parseInt(parts[1], 10);
    const z = Number.parseInt(parts[2], 10);
    if (Number.isInteger(x) && Number.isInteger(z)) return { x, z };
  }
  return { x: 0, z: 0 };
}

export function externalChunkPath(regionPath, chunkX, chunkZ) {
  return path.join(path.dirname(regionPath), `c.${chunkX}.${chunkZ}.mcc`);
}

function nowSeconds() {
  return Math.floor(Date.now() / 1000);
}

export class RegionFile {
  #path;
  #regionX = 0;
  #regionZ = 0;
  #offsets = new Int32Array(CHUNK_COUNT);
  #sectorCounts = new Uint8Array(CHUNK_COUNT);
  #timestamps = new Int32Array(CHUNK_COUNT);
  #pending = new Array(CHUNK_COUNT).fill(null);
  #externalPathFn = null;
  #fd = null;
  #size = 0;
  #closed = false;

  /**
   * 打开区域文件。opts.externalPath(chunkX, chunkZ) 可以覆盖外置 .mcc 的查找方式
   * （快照里的区域对象和 .mcc 对象不在同一个目录，需要从清单解析）。
   */
  static open(filePath, opts = {}) {
    const f = new RegionFile();
    f.#path = path.resolve(filePath);
    const { x, z } = parseRegionName(f.#path);
    f.#regionX = x;
    f.#regionZ = z;
    f.#externalPathFn = typeof opts.externalPath === 'function' ? opts.externalPath : null;
    f.#load();
    return f;
  }

  #externalFor(chunkX, chunkZ) {
    return this.#externalPathFn
      ? this.#externalPathFn(chunkX, chunkZ)
      : externalChunkPath(this.#path, chunkX, chunkZ);
  }

  get path() { return this.#path; }
  get regionX() { return this.#regionX; }
  get regionZ() { return this.#regionZ; }

  #throwIfClosed() {
    if (this.#closed) throw new Error('RegionFile 已关闭');
  }

  #load() {
    const dir = path.dirname(this.#path);
    fs.mkdirSync(dir, { recursive: true });
    if (!fs.existsSync(this.#path)) fs.writeFileSync(this.#path, Buffer.alloc(SECTOR_SIZE * HEADER_SECTORS));
    const fd = fs.openSync(this.#path, 'r');
    try {
      const header = Buffer.alloc(SECTOR_SIZE * HEADER_SECTORS);
      let total = 0;
      while (total < header.length) {
        const n = fs.readSync(fd, header, total, header.length - total, total);
        if (n <= 0) break;
        total += n;
      }
      const stat = fs.fstatSync(fd);
      this.#pending.fill(null);
      for (let i = 0; i < CHUNK_COUNT; i++) {
        const loc = header.readInt32BE(i * 4);
        const offset = (loc >>> 8) & 0xffffff;
        const sectors = loc & 0xff;
        this.#offsets[i] = 0;
        this.#sectorCounts[i] = 0;
        this.#timestamps[i] = 0;
        if (sectors === 0 || offset < HEADER_SECTORS) continue;
        if ((offset + sectors) * SECTOR_SIZE > stat.size) continue;
        this.#offsets[i] = offset;
        this.#sectorCounts[i] = sectors;
        this.#timestamps[i] = header.readInt32BE(SECTOR_SIZE + i * 4);
      }
      this.#fd = fd;
      this.#size = stat.size;
      this.#closed = false;
    } catch (err) {
      fs.closeSync(fd);
      throw err;
    }
  }

  #index(lx, lz) {
    if (!Number.isInteger(lx) || lx < 0 || lx > 31) throw new RangeError(`局部区块 X 越界: ${lx}`);
    if (!Number.isInteger(lz) || lz < 0 || lz > 31) throw new RangeError(`局部区块 Z 越界: ${lz}`);
    return lx + lz * 32;
  }

  hasChunk(lx, lz) {
    this.#throwIfClosed();
    const i = this.#index(lx, lz);
    return this.#pending[i] !== null || this.#offsets[i] !== 0;
  }

  /** 压缩类型原样返回（含 0x80 外置位）；没有区块返回 0。 */
  compressionType(lx, lz) {
    this.#throwIfClosed();
    const i = this.#index(lx, lz);
    if (this.#pending[i]) return this.#pending[i].compression;
    if (this.#offsets[i] === 0) return 0;
    const one = Buffer.alloc(1);
    fs.readSync(this.#fd, one, 0, 1, this.#offsets[i] * SECTOR_SIZE + 4);
    return one[0];
  }

  /** 整个文件里是否出现 LZ4 区块（只认压缩类型，不解压）。 */
  hasLz4() {
    this.#throwIfClosed();
    const one = Buffer.alloc(1);
    for (let i = 0; i < CHUNK_COUNT; i++) {
      let type;
      if (this.#pending[i]) type = this.#pending[i].compression;
      else if (this.#offsets[i] !== 0) {
        fs.readSync(this.#fd, one, 0, 1, this.#offsets[i] * SECTOR_SIZE + 4);
        type = one[0];
      } else continue;
      if ((type & 0x7f) === COMPRESSION.LZ4) return true;
    }
    return false;
  }

  /** 读一个区块并解压；不存在返回 null。LZ4 支持解压。 */
  readChunkRaw(lx, lz) {
    this.#throwIfClosed();
    const i = this.#index(lx, lz);
    const pending = this.#pending[i];
    if (pending) return Buffer.from(pending.nbt);
    if (this.#offsets[i] === 0) return null;

    const offset = this.#offsets[i];
    const sectors = this.#sectorCounts[i];
    if ((offset + sectors) * SECTOR_SIZE > this.#size) throw new Error('区域文件位置项越界');
    const head = Buffer.alloc(5);
    fs.readSync(this.#fd, head, 0, 5, offset * SECTOR_SIZE);
    const length = head.readInt32BE(0);
    const rawType = head[4];
    if (length < 1) throw new Error(`区块长度非法: ${length}`);
    if (length > sectors * SECTOR_SIZE - 4) throw new Error('区块长度超出扇区数');

    const compression = rawType & 0x7f;
    if ((rawType & 0x80) !== 0) {
      const ext = this.#externalFor(this.#regionX * 32 + lx, this.#regionZ * 32 + lz);
      if (!ext || !fs.existsSync(ext)) throw new Error(`外置区块文件不存在: ${ext}`);
      return decompress(compression, fs.readFileSync(ext));
    }
    const payload = Buffer.alloc(length - 1);
    fs.readSync(this.#fd, payload, 0, length - 1, offset * SECTOR_SIZE + 5);
    return decompress(compression, payload);
  }

  /** 写一个区块；nbt 是未压缩的大端 NBT。compressionType 可带 0x80 表示外置。 */
  setChunk(lx, lz, nbt, compressionType = COMPRESSION.ZLIB) {
    this.#throwIfClosed();
    if (!Buffer.isBuffer(nbt)) nbt = Buffer.from(nbt);
    const i = this.#index(lx, lz);
    const compression = compressionType & 0x7f;
    if (compression === COMPRESSION.LZ4) throw new Error('不支持写入 LZ4 压缩的区块');
    if (compression !== 1 && compression !== 2 && compression !== 3) {
      throw new Error(`不支持的压缩类型 ${compression}`);
    }
    this.#pending[i] = { nbt: Buffer.from(nbt), compression: compressionType, timestamp: nowSeconds() };
  }

  #readEntryPayload(i) {
    const offset = this.#offsets[i];
    const sectors = this.#sectorCounts[i];
    if ((offset + sectors) * SECTOR_SIZE > this.#size) throw new Error('区域文件位置项越界');
    const head = Buffer.alloc(5);
    fs.readSync(this.#fd, head, 0, 5, offset * SECTOR_SIZE);
    const length = head.readInt32BE(0);
    const rawType = head[4];
    if (length < 1) throw new Error(`区块长度非法: ${length}`);
    if (length > sectors * SECTOR_SIZE - 4) throw new Error('区块长度超出扇区数');
    let payload;
    if ((rawType & 0x80) !== 0) {
      const lx = i & 31;
      const lz = i >> 5;
      const ext = this.#externalFor(this.#regionX * 32 + lx, this.#regionZ * 32 + lz);
      if (!ext || !fs.existsSync(ext)) throw new Error(`外置区块文件不存在: ${ext}`);
      payload = fs.readFileSync(ext);
    } else {
      payload = Buffer.alloc(length - 1);
      fs.readSync(this.#fd, payload, 0, length - 1, offset * SECTOR_SIZE + 5);
    }
    return { payload, type: rawType, timestamp: this.#timestamps[i] };
  }

  /** 整文件紧凑重排 + 原子替换；targetPath 省略表示写回当前路径。 */
  save(targetPath = null) {
    this.#throwIfClosed();
    const target = path.resolve(targetPath ?? this.#path);
    const { x: targetX, z: targetZ } = parseRegionName(target);

    const entries = [];
    for (let i = 0; i < CHUNK_COUNT; i++) {
      const pending = this.#pending[i];
      if (pending) {
        entries.push({
          index: i,
          payload: compress(pending.compression, pending.nbt),
          type: pending.compression,
          timestamp: pending.timestamp,
        });
      } else if (this.#offsets[i] !== 0) {
        const e = this.#readEntryPayload(i);
        entries.push({ index: i, payload: e.payload, type: e.type, timestamp: e.timestamp });
      }
    }

    let sector = HEADER_SECTORS;
    for (const e of entries) {
      e.external = (e.type & 0x80) !== 0;
      e.offset = sector;
      e.sectors = e.external ? 1 : Math.ceil((e.payload.length + 5) / SECTOR_SIZE);
      if (e.sectors > 255) throw new Error(`区块 ${e.index} 需要 ${e.sectors} 个扇区，超过 255`);
      sector += e.sectors;
      if (sector > 0xffffff) throw new Error('区域文件超过 3 字节扇区偏移上限');
    }

    const header = Buffer.alloc(SECTOR_SIZE * HEADER_SECTORS);
    for (const e of entries) {
      header.writeInt32BE(((e.offset << 8) | e.sectors) | 0, e.index * 4);
      header.writeInt32BE(e.timestamp | 0, SECTOR_SIZE + e.index * 4);
    }

    const dir = path.dirname(target);
    fs.mkdirSync(dir, { recursive: true });
    const tmp = `${target}.tmp`;
    const zeros = Buffer.alloc(SECTOR_SIZE);
    const fd = fs.openSync(tmp, 'w');
    try {
      fs.writeSync(fd, header, 0, header.length, 0);
      let pos = header.length;
      for (const e of entries) {
        const want = e.offset * SECTOR_SIZE;
        if (pos > want) throw new Error('区域文件扇区分配错误');
        while (pos < want) { const n = Math.min(zeros.length, want - pos); fs.writeSync(fd, zeros, 0, n, pos); pos += n; }
        const head = Buffer.alloc(5);
        head.writeInt32BE(e.external ? 1 : e.payload.length + 1, 0);
        head[4] = e.type;
        fs.writeSync(fd, head, 0, 5, pos);
        pos += 5;
        if (!e.external) { fs.writeSync(fd, e.payload, 0, e.payload.length, pos); pos += e.payload.length; }
        const end = (e.offset + e.sectors) * SECTOR_SIZE;
        while (pos < end) { const n = Math.min(zeros.length, end - pos); fs.writeSync(fd, zeros, 0, n, pos); pos += n; }
      }
      fs.fsyncSync(fd);
    } finally {
      fs.closeSync(fd);
    }

    for (const e of entries) {
      if (!e.external) continue;
      const lx = e.index & 31;
      const lz = e.index >> 5;
      writeFileAtomic(externalChunkPath(target, targetX * 32 + lx, targetZ * 32 + lz), e.payload);
    }

    this.#closeFd();
    fs.renameSync(tmp, target);
    this.#path = target;
    this.#regionX = targetX;
    this.#regionZ = targetZ;
    this.#load();
  }

  #closeFd() {
    if (this.#fd !== null) {
      try { fs.closeSync(this.#fd); } catch { /* 已经关掉 */ }
      this.#fd = null;
    }
  }

  close() {
    if (this.#closed) return;
    this.#closed = true;
    this.#closeFd();
  }
}

export function compress(compressionType, nbt) {
  switch (compressionType & 0x7f) {
    case COMPRESSION.GZIP: return zlib.gzipSync(nbt);
    case COMPRESSION.ZLIB: return zlib.deflateSync(nbt);
    case COMPRESSION.NONE: return Buffer.from(nbt);
    case COMPRESSION.LZ4: throw new Error('不支持写入 LZ4 压缩的区块');
    default: throw new Error(`不支持的压缩类型 ${compressionType & 0x7f}`);
  }
}

export function decompress(compression, payload) {
  switch (compression) {
    case COMPRESSION.GZIP: return zlib.gunzipSync(payload);
    case COMPRESSION.ZLIB: return zlib.inflateSync(payload);
    case COMPRESSION.NONE: return payload;
    case COMPRESSION.LZ4: return lz4Decompress(payload);
    default: throw new Error(`未知压缩类型 ${compression}`);
  }
}

function writeFileAtomic(filePath, data) {
  const tmp = `${filePath}.tmp`;
  fs.writeFileSync(tmp, data);
  fs.renameSync(tmp, filePath);
}
