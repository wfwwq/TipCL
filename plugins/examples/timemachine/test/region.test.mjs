import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import zlib from 'node:zlib';
import { COMPRESSION, RegionFile, SECTOR_SIZE } from '../lib/region.mjs';
import { decompressBlock, decompress } from '../lib/lz4.mjs';
import { NbtCompound, NbtInt, NbtString, readNbt, writeNbt } from '../lib/nbt.mjs';
import { BlockStateTable, decodeChunk, encodeChunk } from '../lib/chunk.mjs';

const REAL_SAVE = process.env.TM_REAL_SAVE ?? path.join(os.homedir(), '.capy', 'work', 'tm-inst2', 'saves', 'tm2');

function tempDir(tag) {
  return fs.mkdtempSync(path.join(os.tmpdir(), `tipcl-tm-${tag}-`));
}

function chunkNbt(label) {
  const root = new NbtCompound();
  root.set('DataVersion', new NbtInt(5023));
  root.set('Status', new NbtString('minecraft:full'));
  root.set('label', new NbtString(label));
  const ints = [];
  for (let i = 0; i < 64; i++) ints.push(i * 3);
  return root;
}

test('region：写入三种压缩、重开读取一致，扇区按 8KB 头分配', () => {
  const dir = tempDir('region');
  const file = path.join(dir, 'r.0.0.mca');
  const big = Buffer.alloc(9000, 7);
  const cases = [
    [1, 1, Buffer.concat([writeNbt(chunkNbt('gzip')), big])],
    [2, 2, writeNbt(chunkNbt('zlib'))],
    [3, 3, writeNbt(chunkNbt('raw'))],
  ];
  const region = RegionFile.open(file);
  for (const [lx, type, nbt] of cases) region.setChunk(lx, 0, nbt, type);
  region.save();
  region.close();

  const st = fs.statSync(file);
  assert.equal(st.size % SECTOR_SIZE, 0, '文件大小应是扇区整数倍');
  const head = fs.readFileSync(file).subarray(0, 8192);
  const loc1 = head.readInt32BE(4);
  assert.equal((loc1 >>> 8) & 0xffffff, 2, '第一个区块从第 2 个扇区开始（8KB 头）');
  assert.ok((loc1 & 0xff) >= 1);

  const r2 = RegionFile.open(file);
  for (const [lx, type, nbt] of cases) {
    assert.equal(r2.compressionType(lx, 0), type);
    assert.ok(r2.readChunkRaw(lx, 0).equals(nbt), `区块 ${lx} 内容应一致`);
  }
  assert.equal(r2.hasChunk(5, 5), false);
  assert.equal(r2.readChunkRaw(5, 5), null);
  r2.close();
});

test('region：覆盖写一个区块后其它区块原样保留', () => {
  const dir = tempDir('region2');
  const file = path.join(dir, 'r.0.0.mca');
  const a = writeNbt(chunkNbt('a'));
  const b = writeNbt(chunkNbt('b'));
  let region = RegionFile.open(file);
  region.setChunk(0, 0, a, 2);
  region.setChunk(1, 0, b, 2);
  region.save();
  region.close();

  const changed = writeNbt(chunkNbt('a2'));
  region = RegionFile.open(file);
  region.setChunk(0, 0, changed, 2);
  region.save();
  region.close();

  region = RegionFile.open(file);
  assert.ok(region.readChunkRaw(0, 0).equals(changed));
  assert.ok(region.readChunkRaw(1, 0).equals(b));
  region.close();
});

test('region：外置 .mcc（0x80）读写', () => {
  const dir = tempDir('region-mcc');
  const file = path.join(dir, 'r.3.-2.mca');
  const nbt = writeNbt(chunkNbt('external'));
  let region = RegionFile.open(file);
  region.setChunk(5, 7, nbt, 0x80 | COMPRESSION.ZLIB);
  region.save();
  region.close();

  // chunkX = 3*32 + 5 = 101, chunkZ = -2*32 + 7 = -57
  const mcc = path.join(dir, 'c.101.-57.mcc');
  assert.ok(fs.existsSync(mcc), '应写出外置文件 c.101.-57.mcc');
  assert.ok(zlib.inflateSync(fs.readFileSync(mcc)).equals(nbt));

  region = RegionFile.open(file);
  assert.equal(region.compressionType(5, 7), 0x80 | COMPRESSION.ZLIB);
  assert.ok(region.readChunkRaw(5, 7).equals(nbt), '应能读回外置区块');
  region.close();
});

test('LZ4：裸 block 与 LZ4Block 帧都能解压', () => {
  // "hello" 只有 literals：token 高 4 位 = 5。
  assert.equal(decompressBlock(Buffer.from([0x50, 0x68, 0x65, 0x6c, 0x6c, 0x6f])).toString(), 'hello');
  // "abcabcabc"：literal "abc"（3），match offset 3、长度 6（token 低 4 位 = 2）。
  const block = Buffer.from([0x32, 0x61, 0x62, 0x63, 0x03, 0x00]);
  assert.equal(decompressBlock(block).toString(), 'abcabcabc');

  // LZ4Block 帧：魔数 + flags(0) + 块大小(4) + [压缩长度, 原始长度, 数据]
  const magic = Buffer.from('LZ4Block', 'ascii');
  const payload = Buffer.from([0x50, 0x68, 0x65, 0x6c, 0x6c, 0x6f]);
  const head = Buffer.from([0x00, 0x04]);
  const lens = Buffer.alloc(8);
  lens.writeUInt32LE(payload.length, 0);
  lens.writeUInt32LE(5, 4); // 原始长度是 "hello" 的 5 字节
  const framed = Buffer.concat([magic, head, lens, payload]);
  assert.equal(decompress(framed).toString(), 'hello');
});

test('region：压缩类型 4（LZ4）区块可读', () => {
  const dir = tempDir('region-lz4');
  const file = path.join(dir, 'r.0.0.mca');
  const want = Buffer.from('lz4-payload-ok');
  // 字面量-only LZ4 block。
  const lit = Buffer.concat([Buffer.from([(want.length << 4) & 0xff]), want]);
  const payload = Buffer.alloc(5 + lit.length);
  payload.writeInt32BE(lit.length + 1, 0);
  payload[4] = 4;
  lit.copy(payload, 5);
  const head = Buffer.alloc(SECTOR_SIZE * 2);
  head.writeInt32BE((2 << 8) | 1, 0);
  const sector = Buffer.alloc(SECTOR_SIZE);
  payload.copy(sector, 0);
  fs.writeFileSync(file, Buffer.concat([head, sector]));

  const region = RegionFile.open(file);
  assert.equal(region.compressionType(0, 0), COMPRESSION.LZ4);
  assert.equal(region.readChunkRaw(0, 0).toString(), 'lz4-payload-ok');
  assert.equal(region.hasLz4(), true);
  region.close();
});

test('真实 region：读 → 改一个方块 → 写回 → 再读一致', (t) => {
  const src = path.join(REAL_SAVE, 'dimensions', 'minecraft', 'overworld', 'region', 'r.0.0.mca');
  if (!fs.existsSync(src)) {
    t.skip(`没有真实存档: ${src}`);
    return;
  }
  const dir = tempDir('real-region');
  const file = path.join(dir, 'r.0.0.mca');
  fs.copyFileSync(src, file);

  const table = new BlockStateTable();
  const region = RegionFile.open(file);
  const untouched = region.readChunkRaw(0, 0);

  const chunk = decodeChunk(readNbt(region.readChunkRaw(6, 6)), table);
  const before = chunk.getBlock(4, -60, 4); // 世界坐标 100,-60,100：房子的一块橡木木板
  assert.equal(table.get(before), 'minecraft:oak_planks');
  chunk.setBlock(4, -60, 4, table.air);
  encodeChunk(chunk, table);
  region.setChunk(6, 6, writeNbt(chunk.root), COMPRESSION.ZLIB);
  region.save();
  region.close();

  const again = RegionFile.open(file);
  const after = decodeChunk(readNbt(again.readChunkRaw(6, 6)), table);
  assert.equal(table.get(after.getBlock(4, -60, 4)), 'minecraft:air', '改过的方块应写回');
  assert.equal(table.get(after.getBlock(5, -60, 4)), 'minecraft:oak_planks', '相邻方块不受影响');
  assert.ok(again.readChunkRaw(0, 0).equals(untouched), '没改的区块应逐字节保留');
  again.close();
});
