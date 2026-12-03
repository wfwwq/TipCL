// Minecraft 区域文件的 LZ4（压缩类型 4）解压器。
//
// 真实 26.3（region-file-compression=lz4）落盘的是 lz4-java 的 LZ4BlockOutputStream 块流，
// **不是** LZ4 Frame，也不是单个裸块：每个块 21 字节头 =
//   ASCII "LZ4Block"(8) + token(1) + compressedLength(int32 LE) + originalLength(int32 LE)
//   + XXHash32(seed 0x9747b28c) 的低 28 位(int32 LE)
// token 高 4 位 0x10=原样 / 0x20=LZ4，低 4 位是块大小档位（1 << (10 + nibble)）。
// 原始数据按 64 KiB 切块，末尾补一个长度全 0 的空块。校验字段只有 28 位有效（lz4-java
// 写的是 hash & 0x0FFFFFFF）——与 C# 的 Lz4Block.cs 同一口径。
//
// 也支持不带容器的裸 LZ4 block（第三方实现常见）。只解压，不压缩。

const MAGIC = Buffer.from('LZ4Block', 'ascii');
const HEADER_LENGTH = 21;
const METHOD_RAW = 0x10;
const METHOD_LZ4 = 0x20;
const CHECKSUM_SEED = 0x9747b28c;
const CHECKSUM_MASK = 0x0fffffff;
const MAX_OUTPUT = 64 << 20;

const P1 = 0x9e3779b1; // 2654435761
const P2 = 0x85ebca77; // 2246822519
const P3 = 0xc2b2ae3d; // 3266489917
const P4 = 0x27d4eb2f; // 668265263
const P5 = 0x165667b1; // 374761393

function rotl(x, n) {
  return ((x << n) | (x >>> (32 - n))) >>> 0;
}

function xxRound(acc, input) {
  let a = (acc + Math.imul(input, P2)) >>> 0;
  a = rotl(a, 13);
  return Math.imul(a, P1) >>> 0;
}

/** XXHash32（seed 默认 lz4-java 的 0x9747b28c）。 */
export function xxhash32(data, seed = CHECKSUM_SEED) {
  const len = data.length;
  let pos = 0;
  let h;
  if (len >= 16) {
    let v1 = (seed + P1 + P2) >>> 0;
    let v2 = (seed + P2) >>> 0;
    let v3 = seed >>> 0;
    let v4 = (seed - P1) >>> 0;
    const last = len - 16;
    do {
      v1 = xxRound(v1, data.readUInt32LE(pos)); pos += 4;
      v2 = xxRound(v2, data.readUInt32LE(pos)); pos += 4;
      v3 = xxRound(v3, data.readUInt32LE(pos)); pos += 4;
      v4 = xxRound(v4, data.readUInt32LE(pos)); pos += 4;
    } while (pos <= last);
    h = (rotl(v1, 1) + rotl(v2, 7) + rotl(v3, 12) + rotl(v4, 18)) >>> 0;
  } else {
    h = (seed + P5) >>> 0;
  }
  h = (h + len) >>> 0;
  while (pos + 4 <= len) {
    h = (h + Math.imul(data.readUInt32LE(pos), P3)) >>> 0;
    h = Math.imul(rotl(h, 17), P4) >>> 0;
    pos += 4;
  }
  while (pos < len) {
    h = (h + Math.imul(data[pos], P5)) >>> 0;
    h = Math.imul(rotl(h, 11), P1) >>> 0;
    pos += 1;
  }
  h ^= h >>> 15;
  h = Math.imul(h, P2) >>> 0;
  h ^= h >>> 13;
  h = Math.imul(h, P3) >>> 0;
  h ^= h >>> 16;
  return h >>> 0;
}

/** 是否像 Minecraft 的 LZ4Block 块流（而不是裸 block）。 */
export function isLz4BlockStream(src) {
  if (src.length < HEADER_LENGTH) return false;
  if (!src.subarray(0, 8).equals(MAGIC)) return false;
  const method = src[8] & 0xf0;
  if (method !== METHOD_RAW && method !== METHOD_LZ4) return false;
  const level = 10 + (src[8] & 0x0f);
  const original = src.readInt32LE(13);
  return original >= 0 && original <= 1 << level;
}

/** 解压单个裸 LZ4 block；expectedSize 省略/0 时按需扩容。 */
export function decompressBlock(src, expectedSize = 0) {
  const limit = expectedSize > 0 ? expectedSize : MAX_OUTPUT;
  let out = Buffer.allocUnsafe(expectedSize > 0 ? expectedSize : Math.max(64, Math.min(limit, src.length * 3)));
  let op = 0;
  let ip = 0;

  const grow = (need) => {
    if (op + need <= out.length) return;
    if (op + need > limit) throw new Error(`LZ4：解压结果超过上限 ${limit}`);
    let size = out.length * 2;
    while (size < op + need) size *= 2;
    const next = Buffer.allocUnsafe(Math.min(limit, size));
    out.copy(next, 0, 0, op);
    out = next;
  };

  while (ip < src.length) {
    const token = src[ip++];
    let litLen = token >>> 4;
    if (litLen === 15) {
      let b;
      do {
        if (ip >= src.length) throw new Error('LZ4：literal 长度越界');
        b = src[ip++];
        litLen += b;
      } while (b === 255);
    }
    if (ip + litLen > src.length) throw new Error('LZ4：literal 数据越界');
    grow(litLen);
    src.copy(out, op, ip, ip + litLen);
    ip += litLen;
    op += litLen;

    if (ip >= src.length) break; // 最后一个序列只有 literals

    if (ip + 2 > src.length) throw new Error('LZ4：match offset 越界');
    const offset = src[ip] | (src[ip + 1] << 8);
    ip += 2;
    if (offset === 0 || offset > op) throw new Error('LZ4：match offset 非法');

    let matchLen = token & 0x0f;
    if (matchLen === 15) {
      let b;
      do {
        if (ip >= src.length) throw new Error('LZ4：match 长度越界');
        b = src[ip++];
        matchLen += b;
      } while (b === 255);
    }
    matchLen += 4;
    grow(matchLen);
    let from = op - offset;
    for (let i = 0; i < matchLen; i++) out[op++] = out[from++];
  }

  if (expectedSize > 0 && op !== expectedSize) {
    throw new Error(`LZ4：解压长度 ${op} 与声明 ${expectedSize} 不一致`);
  }
  return out.subarray(0, op);
}

/** 解压 Minecraft 区域文件里的 LZ4 负载（LZ4Block 块流或裸 block）。 */
export function decompress(src) {
  if (!src.length) return Buffer.alloc(0);
  if (!isLz4BlockStream(src)) return decompressBlock(src);

  const chunks = [];
  let pos = 0;
  while (pos < src.length) {
    if (src.length - pos < HEADER_LENGTH) throw new Error('LZ4：块头被截断');
    if (!src.subarray(pos, pos + 8).equals(MAGIC)) throw new Error('LZ4：块标记错误');
    const token = src[pos + 8];
    const method = token & 0xf0;
    const level = 10 + (token & 0x0f);
    const compressedLength = src.readInt32LE(pos + 9);
    const originalLength = src.readInt32LE(pos + 13);
    const checksum = src.readUInt32LE(pos + 17);
    pos += HEADER_LENGTH;

    if (method !== METHOD_RAW && method !== METHOD_LZ4) throw new Error('LZ4：未知块算法');
    if (originalLength < 0 || compressedLength < 0
      || originalLength > 1 << level
      || (originalLength === 0) !== (compressedLength === 0)
      || (method === METHOD_RAW && originalLength !== compressedLength)) {
      throw new Error('LZ4：块头字段非法');
    }
    if (originalLength === 0) {
      if (checksum !== 0) throw new Error('LZ4：收尾块校验值非 0');
      break;
    }
    if (src.length - pos < compressedLength) throw new Error('LZ4：块数据被截断');

    const block = src.subarray(pos, pos + compressedLength);
    pos += compressedLength;
    const decoded = method === METHOD_RAW ? Buffer.from(block) : decompressBlock(block, originalLength);
    if ((xxhash32(decoded) & CHECKSUM_MASK) !== (checksum & CHECKSUM_MASK)) {
      throw new Error('LZ4：块校验失败');
    }
    chunks.push(decoded);
  }
  return Buffer.concat(chunks);
}

/** 兼容旧名字（之前的版本把它叫 frame）。 */
export const isLz4Framed = isLz4BlockStream;
