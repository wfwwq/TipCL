// 最小 LZ4 block 解压器（只解压，不压缩）。
//
// Minecraft 的区域文件压缩类型 4 是 LZ4。这里同时支持两种常见负载：
//   1. 裸 LZ4 block（token + literals + match，无帧头）；
//   2. net.jpountz LZ4BlockOutputStream 的帧（魔数 "LZ4Block" + 版本 + 块大小字节，
//      之后每块是 4 字节小端压缩长度 + 4 字节小端原始长度 + 数据）。
// 帧里的校验和没有开启（版本字节最高位为 0）时不做校验；开启时抛错而不是假装支持。

const MAGIC = Buffer.from([0x4c, 0x5a, 0x34, 0x42, 0x6c, 0x6f, 0x63, 0x6b]); // "LZ4Block"

export function isLz4Framed(src) {
  return src.length >= MAGIC.length && src.subarray(0, MAGIC.length).equals(MAGIC);
}

/** 解压裸 LZ4 block。 */
export function decompressBlock(src, expectedSize = 0) {
  let out = Buffer.allocUnsafe(Math.max(64, expectedSize || Math.max(64, src.length * 4)));
  let op = 0;
  let ip = 0;
  const grow = (need) => {
    if (op + need <= out.length) return;
    let size = out.length * 2;
    while (size < op + need) size *= 2;
    const next = Buffer.allocUnsafe(size);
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

  if (expectedSize && op !== expectedSize) {
    throw new Error(`LZ4：解压长度 ${op} 与声明 ${expectedSize} 不一致`);
  }
  return out.subarray(0, op);
}

/** 解压 Minecraft 区域文件里的 LZ4 负载（裸 block 或 LZ4Block 帧）。 */
export function decompress(src) {
  if (!isLz4Framed(src)) return decompressBlock(src);
  let ip = MAGIC.length;
  if (ip + 2 > src.length) throw new Error('LZ4 帧头截断');
  const flags = src[ip++];
  if ((flags & 0x80) !== 0) throw new Error('LZ4 帧：不支持带校验和的负载');
  ip += 1; // 块大小字节
  const chunks = [];
  while (ip < src.length) {
    if (ip + 8 > src.length) throw new Error('LZ4 帧：块头截断');
    const compressed = src.readUInt32LE(ip); ip += 4;
    const original = src.readUInt32LE(ip); ip += 4;
    if (ip + compressed > src.length) throw new Error('LZ4 帧：块数据截断');
    const block = src.subarray(ip, ip + compressed);
    ip += compressed;
    chunks.push(compressed === original ? Buffer.from(block) : decompressBlock(block, original));
  }
  return Buffer.concat(chunks);
}
