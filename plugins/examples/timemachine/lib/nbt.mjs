// 大端 NBT 编解码（Node 内置模块，无第三方依赖）。
//
// 目标与 C# 参考实现（src/TipCL.Core/Launcher/Rollback/Nbt/NbtIo.cs）一致：
//   * Compound 保留键的插入顺序，写出时按原顺序；
//   * List 记录元素类型，空列表也写元素类型；
//   * 字符串用 Java Modified UTF-8（U+0000 → C0 80，增补平面按 CESU-8 拆成两个代理）；
//   * Long / LongArray 用 BigInt，float/double 按 IEEE 754 读写（普通数值往返一致）；
//   * 根标签固定写空名字（Minecraft 的 level.dat 与区块根都是空串）。
//
import zlib from 'node:zlib';

// 读进来的树可以原样写回：readNbt(buf) → writeNbt(tree) 与输入逐字节一致（前提是
// 输入本身规范：根是 Compound、字符串是 Modified UTF-8）。

export const TagType = Object.freeze({
  End: 0,
  Byte: 1,
  Short: 2,
  Int: 3,
  Long: 4,
  Float: 5,
  Double: 6,
  ByteArray: 7,
  String: 8,
  List: 9,
  Compound: 10,
  IntArray: 11,
  LongArray: 12,
});

const MAX_DEPTH = 512;

class NbtTag {
  constructor(type, value) {
    this.type = type;
    this.value = value;
  }

  clone() {
    throw new Error('clone() 未实现');
  }
}

export class NbtByte extends NbtTag {
  constructor(value = 0) { super(TagType.Byte, value | 0); }
  clone() { return new NbtByte(this.value); }
}

export class NbtShort extends NbtTag {
  constructor(value = 0) { super(TagType.Short, value | 0); }
  clone() { return new NbtShort(this.value); }
}

export class NbtInt extends NbtTag {
  constructor(value = 0) { super(TagType.Int, value | 0); }
  clone() { return new NbtInt(this.value); }
}

export class NbtLong extends NbtTag {
  constructor(value = 0n) { super(TagType.Long, typeof value === 'bigint' ? value : BigInt(value)); }
  clone() { return new NbtLong(this.value); }
}

export class NbtFloat extends NbtTag {
  constructor(value = 0) { super(TagType.Float, value); }
  clone() { return new NbtFloat(this.value); }
}

export class NbtDouble extends NbtTag {
  constructor(value = 0) { super(TagType.Double, value); }
  clone() { return new NbtDouble(this.value); }
}

export class NbtString extends NbtTag {
  constructor(value = '') { super(TagType.String, value ?? ''); }
  clone() { return new NbtString(this.value); }
}

export class NbtByteArray extends NbtTag {
  constructor(value = Buffer.alloc(0)) { super(TagType.ByteArray, Buffer.from(value)); }
  clone() { return new NbtByteArray(this.value); }
}

export class NbtIntArray extends NbtTag {
  constructor(value = new Int32Array(0)) { super(TagType.IntArray, Int32Array.from(value)); }
  clone() { return new NbtIntArray(this.value); }
}

export class NbtLongArray extends NbtTag {
  constructor(value = new BigInt64Array(0)) { super(TagType.LongArray, BigInt64Array.from(value)); }
  clone() { return new NbtLongArray(this.value); }
}

/** 有序键值表：Map 保留插入顺序，重复键按最后一次赋值、位置不变。 */
export class NbtCompound extends NbtTag {
  #map = new Map();

  constructor(entries = []) {
    super(TagType.Compound, null);
    this.value = this;
    for (const [name, tag] of entries) this.set(name, tag);
  }

  get size() { return this.#map.size; }

  set(name, tag) {
    if (tag == null) { this.#map.delete(name); return this; }
    if (!(tag instanceof NbtTag)) throw new TypeError(`NBT 键 ${name} 的值不是标签`);
    this.#map.set(name, tag);
    return this;
  }

  get(name) { return this.#map.get(name); }
  has(name) { return this.#map.has(name); }
  delete(name) { return this.#map.delete(name); }
  keys() { return this.#map.keys(); }
  values() { return this.#map.values(); }
  entries() { return this.#map.entries(); }
  [Symbol.iterator]() { return this.#map.entries(); }

  getString(name, fallback = '') {
    const t = this.#map.get(name);
    return t instanceof NbtString ? t.value : fallback;
  }

  getInt(name, fallback = 0) {
    const t = this.#map.get(name);
    if (t instanceof NbtByte || t instanceof NbtShort || t instanceof NbtInt) return t.value;
    if (t instanceof NbtLong) return Number(t.value);
    return fallback;
  }

  getLong(name, fallback = 0n) {
    const t = this.#map.get(name);
    return t instanceof NbtLong ? t.value : fallback;
  }

  getByte(name, fallback = 0) {
    const t = this.#map.get(name);
    return t instanceof NbtByte ? t.value : fallback;
  }

  getCompound(name) {
    const t = this.#map.get(name);
    return t instanceof NbtCompound ? t : null;
  }

  getList(name) {
    const t = this.#map.get(name);
    return t instanceof NbtList ? t : null;
  }

  getIntArray(name) {
    const t = this.#map.get(name);
    return t instanceof NbtIntArray ? t.value : null;
  }

  getLongArray(name) {
    const t = this.#map.get(name);
    return t instanceof NbtLongArray ? t.value : null;
  }

  clone() {
    const c = new NbtCompound();
    for (const [k, v] of this.#map) c.set(k, v.clone());
    return c;
  }
}

export class NbtList extends NbtTag {
  constructor(elementType = TagType.End, items = []) {
    super(TagType.List, { elementType, items: [] });
    for (const item of items) this.add(item);
  }

  get elementType() { return this.value.elementType; }
  get items() { return this.value.items; }
  get length() { return this.value.items.length; }
  get size() { return this.value.items.length; }
  get(i) { return this.value.items[i]; }
  [Symbol.iterator]() { return this.value.items[Symbol.iterator](); }

  add(tag) {
    if (!(tag instanceof NbtTag)) throw new TypeError('NBT List 元素不是标签');
    if (this.value.items.length === 0) this.value.elementType = tag.type;
    else if (tag.type !== this.value.elementType) {
      throw new Error(`NBT List 元素类型不一致：声明 ${this.value.elementType}，实际 ${tag.type}`);
    }
    this.value.items.push(tag);
    return this;
  }

  clone() {
    return new NbtList(this.value.elementType, this.value.items.map((t) => t.clone()));
  }
}

// ————— Modified UTF-8 —————

function decodeModifiedUtf8(buf, offset, length) {
  const units = [];
  const end = offset + length;
  let i = offset;
  while (i < end) {
    const b = buf[i];
    if (b < 0x80) {
      units.push(b);
      i += 1;
    } else if ((b & 0xe0) === 0xc0) {
      if (i + 1 >= end) throw new Error('Modified UTF-8 截断');
      const b2 = buf[i + 1];
      if ((b2 & 0xc0) !== 0x80) throw new Error('Modified UTF-8 非法');
      units.push(((b & 0x1f) << 6) | (b2 & 0x3f));
      i += 2;
    } else if ((b & 0xf0) === 0xe0) {
      if (i + 2 >= end) throw new Error('Modified UTF-8 截断');
      const b2 = buf[i + 1];
      const b3 = buf[i + 2];
      if ((b2 & 0xc0) !== 0x80 || (b3 & 0xc0) !== 0x80) throw new Error('Modified UTF-8 非法');
      units.push(((b & 0x0f) << 12) | ((b2 & 0x3f) << 6) | (b3 & 0x3f));
      i += 3;
    } else {
      throw new Error('Modified UTF-8 非法（不支持 4 字节序列）');
    }
  }
  let out = '';
  for (let k = 0; k < units.length; k += 4096) {
    out += String.fromCharCode(...units.slice(k, k + 4096));
  }
  return out;
}

function encodeModifiedUtf8(str) {
  const chunks = [];
  let chunk = Buffer.allocUnsafe(Math.min(4096, Math.max(16, str.length * 3)));
  let n = 0;
  const flush = () => { chunks.push(chunk.subarray(0, n)); chunk = Buffer.allocUnsafe(Math.max(64, Math.min(4096, str.length * 3 - n))); n = 0; };
  for (let i = 0; i < str.length; i++) {
    const c = str.charCodeAt(i);
    const need = c >= 0x0001 && c <= 0x007f ? 1 : c <= 0x07ff ? 2 : 3;
    if (n + need > chunk.length) flush();
    if (c >= 0x0001 && c <= 0x007f) {
      chunk[n++] = c;
    } else if (c <= 0x07ff) {
      chunk[n++] = 0xc0 | ((c >> 6) & 0x1f);
      chunk[n++] = 0x80 | (c & 0x3f);
    } else {
      chunk[n++] = 0xe0 | ((c >> 12) & 0x0f);
      chunk[n++] = 0x80 | ((c >> 6) & 0x3f);
      chunk[n++] = 0x80 | (c & 0x3f);
    }
  }
  chunks.push(chunk.subarray(0, n));
  return Buffer.concat(chunks);
}

// ————— 读 —————

class Reader {
  constructor(buf, offset, end) {
    this.buf = buf;
    this.pos = offset;
    this.end = end;
  }

  need(n) {
    if (n < 0 || this.pos + n > this.end) throw new Error('NBT 越界');
  }

  u8() {
    this.need(1);
    return this.buf[this.pos++];
  }

  i16() {
    this.need(2);
    const v = this.buf.readInt16BE(this.pos);
    this.pos += 2;
    return v;
  }

  u16() {
    this.need(2);
    const v = this.buf.readUInt16BE(this.pos);
    this.pos += 2;
    return v;
  }

  i32() {
    this.need(4);
    const v = this.buf.readInt32BE(this.pos);
    this.pos += 4;
    return v;
  }

  i64() {
    this.need(8);
    const v = this.buf.readBigInt64BE(this.pos);
    this.pos += 8;
    return v;
  }

  f32() {
    this.need(4);
    const v = this.buf.readFloatBE(this.pos);
    this.pos += 4;
    return v;
  }

  f64() {
    this.need(8);
    const v = this.buf.readDoubleBE(this.pos);
    this.pos += 8;
    return v;
  }

  str() {
    const len = this.u16();
    this.need(len);
    const s = decodeModifiedUtf8(this.buf, this.pos, len);
    this.pos += len;
    return s;
  }

  compoundPayload(depth) {
    if (depth > MAX_DEPTH) throw new Error('NBT 嵌套过深');
    const c = new NbtCompound();
    while (true) {
      const type = this.u8();
      if (type === TagType.End) break;
      if (type > TagType.LongArray) throw new Error(`未知 NBT 类型 ${type}`);
      const name = this.str();
      c.set(name, this.payload(type, depth + 1));
    }
    return c;
  }

  payload(type, depth) {
    if (depth > MAX_DEPTH) throw new Error('NBT 嵌套过深');
    switch (type) {
      case TagType.Byte: return new NbtByte(this.u8() << 24 >> 24);
      case TagType.Short: return new NbtShort(this.i16());
      case TagType.Int: return new NbtInt(this.i32());
      case TagType.Long: return new NbtLong(this.i64());
      case TagType.Float: return new NbtFloat(this.f32());
      case TagType.Double: return new NbtDouble(this.f64());
      case TagType.ByteArray: {
        const n = this.i32();
        if (n < 0) throw new Error('NBT ByteArray 长度为负');
        this.need(n);
        const a = Buffer.from(this.buf.subarray(this.pos, this.pos + n));
        this.pos += n;
        return new NbtByteArray(a);
      }
      case TagType.String: return new NbtString(this.str());
      case TagType.List: {
        const et = this.u8();
        const n = this.i32();
        if (n < 0) throw new Error('NBT List 长度为负');
        if (et > TagType.LongArray) throw new Error(`未知 NBT 类型 ${et}`);
        if (n > 0 && et === TagType.End) throw new Error('非空 List 的元素类型不能是 End');
        const list = new NbtList(et);
        for (let i = 0; i < n; i++) list.items.push(this.payload(et, depth + 1));
        return list;
      }
      case TagType.Compound: return this.compoundPayload(depth);
      case TagType.IntArray: {
        const n = this.i32();
        if (n < 0) throw new Error('NBT IntArray 长度为负');
        if (n > (this.end - this.pos) / 4) throw new Error('NBT 越界');
        const a = new Int32Array(n);
        for (let i = 0; i < n; i++) { a[i] = this.buf.readInt32BE(this.pos); this.pos += 4; }
        return new NbtIntArray(a);
      }
      case TagType.LongArray: {
        const n = this.i32();
        if (n < 0) throw new Error('NBT LongArray 长度为负');
        if (n > (this.end - this.pos) / 8) throw new Error('NBT 越界');
        const a = new BigInt64Array(n);
        for (let i = 0; i < n; i++) { a[i] = this.buf.readBigInt64BE(this.pos); this.pos += 8; }
        return new NbtLongArray(a);
      }
      default:
        throw new Error(`未知 NBT 类型 ${type}`);
    }
  }
}

/** 从 Buffer 读一棵 NBT 树；根必须是 Compound。 */
export function readNbt(buffer, offset = 0, length = undefined) {
  if (!Buffer.isBuffer(buffer)) buffer = Buffer.from(buffer);
  const end = length === undefined ? buffer.length : offset + length;
  if (offset < 0 || offset > buffer.length || end > buffer.length) throw new RangeError('NBT 读取范围非法');
  const r = new Reader(buffer, offset, end);
  const type = r.u8();
  if (type !== TagType.Compound) throw new Error(`NBT 根标签必须是 Compound(10)，实际 ${type}`);
  r.str();
  return r.compoundPayload(0);
}

// ————— 写 —————

class Writer {
  constructor() {
    this.buf = Buffer.allocUnsafe(8192);
    this.pos = 0;
  }

  ensure(n) {
    if (this.pos + n <= this.buf.length) return;
    let size = this.buf.length * 2;
    while (size < this.pos + n) size *= 2;
    const next = Buffer.allocUnsafe(size);
    this.buf.copy(next, 0, 0, this.pos);
    this.buf = next;
  }

  u8(v) { this.ensure(1); this.buf[this.pos++] = v & 0xff; }
  i16(v) { this.ensure(2); this.buf.writeInt16BE(v, this.pos); this.pos += 2; }
  u16(v) { this.ensure(2); this.buf.writeUInt16BE(v, this.pos); this.pos += 2; }
  i32(v) { this.ensure(4); this.buf.writeInt32BE(v, this.pos); this.pos += 4; }
  i64(v) { this.ensure(8); this.buf.writeBigInt64BE(v, this.pos); this.pos += 8; }
  f32(v) { this.ensure(4); this.buf.writeFloatBE(v, this.pos); this.pos += 4; }
  f64(v) { this.ensure(8); this.buf.writeDoubleBE(v, this.pos); this.pos += 8; }

  bytes(buf) {
    this.ensure(buf.length);
    buf.copy(this.buf, this.pos);
    this.pos += buf.length;
  }

  str(s) {
    const b = encodeModifiedUtf8(s ?? '');
    if (b.length > 0xffff) throw new Error(`NBT 字符串超过 65535 字节（${b.length}）`);
    this.u16(b.length);
    this.bytes(b);
  }

  compoundPayload(c, depth) {
    if (depth > MAX_DEPTH) throw new Error('NBT 嵌套过深');
    for (const [name, tag] of c) {
      if (tag == null) throw new Error(`NBT 键 ${name} 的值为 null`);
      this.u8(tag.type);
      this.str(name);
      this.payload(tag, depth + 1);
    }
    this.u8(0);
  }

  payload(tag, depth) {
    if (depth > MAX_DEPTH) throw new Error('NBT 嵌套过深');
    switch (tag.type) {
      case TagType.Byte: this.u8(tag.value); break;
      case TagType.Short: this.i16(tag.value); break;
      case TagType.Int: this.i32(tag.value); break;
      case TagType.Long: this.i64(tag.value); break;
      case TagType.Float: this.f32(tag.value); break;
      case TagType.Double: this.f64(tag.value); break;
      case TagType.ByteArray: {
        const a = tag.value;
        this.i32(a.length);
        this.bytes(a);
        break;
      }
      case TagType.String: this.str(tag.value); break;
      case TagType.List: {
        const { elementType, items } = tag.value;
        this.u8(elementType);
        this.i32(items.length);
        for (const item of items) {
          if (item == null) throw new Error('NBT List 元素为 null');
          if (item.type !== elementType) {
            throw new Error(`NBT List 元素类型不一致：声明 ${elementType}，实际 ${item.type}`);
          }
          this.payload(item, depth + 1);
        }
        break;
      }
      case TagType.Compound: this.compoundPayload(tag, depth); break;
      case TagType.IntArray: {
        const a = tag.value;
        this.i32(a.length);
        for (let i = 0; i < a.length; i++) this.i32(a[i]);
        break;
      }
      case TagType.LongArray: {
        const a = tag.value;
        this.i32(a.length);
        for (let i = 0; i < a.length; i++) this.i64(a[i]);
        break;
      }
      default:
        throw new Error(`未知 NBT 类型 ${tag.type}`);
    }
  }

  finish() {
    return Buffer.from(this.buf.subarray(0, this.pos));
  }
}

/** 写一棵 NBT 树（根必须是 Compound），返回未压缩字节。 */
export function writeNbt(root) {
  if (!(root instanceof NbtCompound)) throw new TypeError('NBT 根标签必须是 Compound(10)');
  const w = new Writer();
  w.u8(TagType.Compound);
  w.str('');
  w.compoundPayload(root, 0);
  return w.finish();
}

// ————— 压缩包装（level.dat 用 gzip，.mca 区块用 zlib 或裸数据） —————

export function readNbtGzip(buffer) {
  return readNbt(zlib.gunzipSync(buffer));
}

export function writeNbtGzip(root) {
  return zlib.gzipSync(writeNbt(root));
}

export function readNbtZlib(buffer) {
  return readNbt(zlib.inflateSync(buffer));
}

export function writeNbtZlib(root) {
  return zlib.deflateSync(writeNbt(root));
}
