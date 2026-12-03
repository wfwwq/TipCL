// 区块 NBT ⇄ 方块状态数组（1.18+ / 26.x 格式）。
//
// 已用真实 26.3 存档校准（DataVersion 5023）：
//   * sections[].block_states.palette 是 **字符串列表**（"minecraft:oak_planks"、
//     "minecraft:oak_stairs[facing=north,half=bottom,shape=straight,waterlogged=false]"），
//     不是 1.18–1.21 的 {Name, Properties} 复合标签；
//   * 没有 block_states.data 的 section 就是整段 palette[0]（通常是空气）；
//   * data 是 long 数组，位宽 = max(4, ceil(log2(palette 项数)))，每个 long 内不跨值；
//   * block_entities 在区块根下（不是 section 里），坐标是绝对世界坐标；
//   * isLightOn 是根下的 byte。
// 编码器按解码时看到的 palette 写法写回（字符串 / 26.x 的 {id, properties} / {Name, Properties}），
// 其余键（biomes、SkyLight、Heightmaps …）原样保留。

import { NbtByte, NbtCompound, NbtList, NbtLongArray, NbtString, TagType } from './nbt.mjs';

const AIR = 'minecraft:air';
const MC = 'minecraft:';

/** 规范化：属性按键名序数排序，拼成 minecraft:oak_door[facing=east,half=lower]。 */
export function canonicalState(name, properties = null) {
  if (!name) name = AIR;
  if (!properties) return name;
  const keys = properties instanceof Map ? [...properties.keys()] : Object.keys(properties);
  if (keys.length === 0) return name;
  keys.sort();
  const parts = keys.map((k) => `${k}=${properties instanceof Map ? properties.get(k) : properties[k]}`);
  return `${name}[${parts.join(',')}]`;
}

function splitCanonical(canonical) {
  const bracket = canonical.indexOf('[');
  if (bracket < 0) return { name: canonical, properties: [] };
  const name = canonical.slice(0, bracket);
  const inner = canonical.slice(bracket + 1).replace(/\]$/, '');
  const properties = [];
  for (const pair of inner.split(',')) {
    const eq = pair.indexOf('=');
    if (eq <= 0) continue;
    properties.push([pair.slice(0, eq), pair.slice(eq + 1)]);
  }
  return { name, properties };
}

/** 方块状态全局 intern 表：规范化字符串 ↔ 整数 id。diff / 聚类 / 时间线只比较整数。 */
export class BlockStateTable {
  #states = [];
  #ids = new Map();

  get size() { return this.#states.length; }

  get air() { return this.intern(AIR); }

  intern(canonical) {
    const key = canonical || AIR;
    const hit = this.#ids.get(key);
    if (hit !== undefined) return hit;
    const id = this.#states.length;
    this.#states.push(key);
    this.#ids.set(key, id);
    return id;
  }

  tryGet(canonical) {
    const hit = this.#ids.get(canonical ?? '');
    return hit === undefined ? -1 : hit;
  }

  get(id) {
    return id >= 0 && id < this.#states.length ? this.#states[id] : AIR;
  }

  nameOf(id) {
    const s = this.get(id);
    const i = s.indexOf('[');
    return i < 0 ? s : s.slice(0, i);
  }

  propertiesOf(id) {
    const s = this.get(id);
    const i = s.indexOf('[');
    return i < 0 ? '' : s.slice(i + 1).replace(/\]$/, '');
  }

  /** 属性串 "facing=east,half=upper" 里取一个键；没有返回 null。 */
  propOf(id, key) {
    const props = this.propertiesOf(id);
    if (!props) return null;
    for (const pair of props.split(',')) {
      const eq = pair.indexOf('=');
      if (eq > 0 && pair.slice(0, eq) === key) return pair.slice(eq + 1);
    }
    return null;
  }
}

function paletteStyleOf(palette) {
  const first = palette.length > 0 ? palette.get(0) : null;
  if (first instanceof NbtString) return 'string';
  if (first instanceof NbtCompound && !first.has('Name') && (first.has('id') || first.has(''))) return 'id';
  return 'name';
}

function stateOfPaletteEntry(entry) {
  if (entry instanceof NbtString) return entry.value;
  if (!(entry instanceof NbtCompound)) throw new Error('palette 项既不是 String 也不是 Compound');
  let name = entry.getString('Name', '');
  if (!name && entry.get('') instanceof NbtString) name = entry.get('').value;
  if (!name) name = entry.getString('id', AIR);
  const propsTag = entry.getCompound('Properties') ?? entry.getCompound('properties');
  if (!propsTag || propsTag.size === 0) return canonicalState(name, null);
  const props = new Map();
  for (const [k, tag] of propsTag) props.set(k, scalarText(tag));
  return canonicalState(name, props);
}

function scalarText(tag) {
  switch (tag.type) {
    case TagType.String: return tag.value;
    case TagType.Byte:
    case TagType.Short:
    case TagType.Int: return String(tag.value);
    case TagType.Long: return tag.value.toString();
    case TagType.Float:
    case TagType.Double: return String(tag.value);
    default: throw new Error(`不支持的属性值类型 ${tag.type}`);
  }
}

function stateToNbt(canonical, style) {
  const { name, properties } = splitCanonical(canonical);
  if (style === 'string') return new NbtString(canonical);
  if (style === 'id') {
    const c = new NbtCompound();
    if (properties.length === 0) {
      c.set('', new NbtString(name));
      return c;
    }
    c.set('id', new NbtString(name));
    const props = new NbtCompound();
    for (const [k, v] of properties) props.set(k, new NbtString(v));
    c.set('properties', props);
    return c;
  }
  const c = new NbtCompound();
  c.set('Name', new NbtString(name));
  if (properties.length > 0) {
    const props = new NbtCompound();
    for (const [k, v] of properties) props.set(k, new NbtString(v));
    c.set('Properties', props);
  }
  return c;
}

/** 1.18+ 位宽：max(4, ceil(log2(paletteCount)))，1 项时 0（没有 data）。 */
export function bitsFor(paletteCount) {
  if (paletteCount <= 1) return 0;
  return Math.max(4, 32 - Math.clz32(paletteCount - 1));
}

export function packStates(paletteCount, blocks) {
  if (blocks.length !== 4096) throw new Error('blocks 必须 4096 项');
  const bits = bitsFor(paletteCount);
  if (bits === 0) return new BigInt64Array(0);
  const perLong = Math.floor(64 / bits);
  const mask = (1n << BigInt(bits)) - 1n;
  const data = new BigInt64Array(Math.ceil(blocks.length / perLong));
  for (let i = 0; i < blocks.length; i++) {
    if (blocks[i] >= paletteCount) throw new Error(`方块索引 ${blocks[i]} 超出 palette 项数 ${paletteCount}`);
    data[Math.floor(i / perLong)] |= (BigInt(blocks[i]) & mask) << BigInt((i % perLong) * bits);
  }
  return data;
}

export function unpackStates(data, paletteCount) {
  const blocks = new Uint16Array(4096);
  const bits = bitsFor(paletteCount);
  if (bits === 0) return blocks;
  if (data == null) throw new Error('section 缺少 block_states.data');
  const perLong = Math.floor(64 / bits);
  const need = Math.ceil(4096 / perLong);
  if (data.length < need) throw new Error(`block_states.data 长度 ${data.length}，至少需要 ${need}`);
  const mask = (1n << BigInt(bits)) - 1n;
  for (let i = 0; i < 4096; i++) {
    const v = Number((BigInt.asUintN(64, data[Math.floor(i / perLong)]) >> BigInt((i % perLong) * bits)) & mask);
    if (v >= paletteCount) throw new Error(`block_states.data 里的索引 ${v} 超出 palette 项数 ${paletteCount}`);
    blocks[i] = v;
  }
  return blocks;
}

function sectionY(sec) {
  const t = sec.get('Y');
  if (!t) return 0;
  switch (t.type) {
    case TagType.Byte:
    case TagType.Short:
    case TagType.Int: return t.value;
    case TagType.Long: return Number(t.value);
    default: return 0;
  }
}

export function blockEntityKey(x, y, z) {
  return `${x},${y},${z}`;
}

/** 解出来的区块：保留原始 NBT 树，sections / blockEntities 是便于读写的视图。 */
export class DecodedChunk {
  constructor(root, table) {
    this.root = root;
    this.table = table;
    this.dataVersion = root.getInt('DataVersion');
    this.status = root.getString('Status');
    this.sections = new Map(); // y → { y, paletteIds: number[], blocks: Uint16Array }
    this.blockEntities = new Map(); // "x,y,z" → NbtCompound
    this.style = 'string';
  }

  get airId() {
    return this.table.air;
  }

  /** 读区块内某个方块；lx/lz 是 0..15 局部坐标，ly 是绝对世界 Y。 */
  getBlock(lx, ly, lz) {
    const sec = this.sections.get(ly >> 4);
    if (!sec) return this.airId;
    const i = ((ly & 15) << 8) | ((lz & 15) << 4) | (lx & 15);
    const pi = sec.blocks[i];
    return pi < sec.paletteIds.length ? sec.paletteIds[pi] : this.airId;
  }

  /** 写区块内某个方块；缺 section 时新建一个整段空气的 section。 */
  setBlock(lx, ly, lz, id) {
    if (id < 0) throw new RangeError(`方块状态 id 不能为负: ${id}`);
    const sy = ly >> 4;
    let sec = this.sections.get(sy);
    if (!sec) {
      sec = { y: sy, paletteIds: [this.airId], blocks: new Uint16Array(4096) };
      this.sections.set(sy, sec);
    }
    let pi = sec.paletteIds.indexOf(id);
    if (pi < 0) {
      if (sec.paletteIds.length >= 0xffff) throw new Error(`section ${sy} 的 palette 超过 65535 项`);
      sec.paletteIds.push(id);
      pi = sec.paletteIds.length - 1;
    }
    sec.blocks[((ly & 15) << 8) | ((lz & 15) << 4) | (lx & 15)] = pi;
  }

  getBlockEntity(x, y, z) {
    return this.blockEntities.get(blockEntityKey(x, y, z)) ?? null;
  }

  setBlockEntity(x, y, z, tag) {
    if (tag == null) this.blockEntities.delete(blockEntityKey(x, y, z));
    else this.blockEntities.set(blockEntityKey(x, y, z), tag);
  }
}

export function decodeChunk(root, table) {
  if (!(root instanceof NbtCompound)) throw new TypeError('decodeChunk 需要区块根 Compound');
  if (!table) table = new BlockStateTable();
  const chunk = new DecodedChunk(root, table);

  const sections = root.getList('sections');
  if (sections) {
    for (const t of sections) {
      if (!(t instanceof NbtCompound)) continue;
      const y = sectionY(t);
      const states = t.getCompound('block_states');
      if (!states) continue;
      const palette = states.getList('palette');
      if (!palette || palette.length === 0) continue;

      const paletteIds = new Array(palette.length);
      for (let i = 0; i < palette.length; i++) paletteIds[i] = table.intern(stateOfPaletteEntry(palette.get(i)));

      const blocks = unpackStates(states.getLongArray('data'), paletteIds.length);
      const style = paletteStyleOf(palette);
      chunk.sections.set(y, { y, paletteIds, blocks, style });
      if (chunk.sections.size === 1) chunk.style = style;
    }
  }

  const entities = root.getList('block_entities');
  if (entities) {
    for (const t of entities) {
      if (!(t instanceof NbtCompound)) continue;
      chunk.blockEntities.set(blockEntityKey(t.getInt('x'), t.getInt('y'), t.getInt('z')), t);
    }
  }
  return chunk;
}

function writeStates(states, data, table, style) {
  if (!data.paletteIds || data.paletteIds.length === 0) throw new Error(`section ${data.y} 的 palette 为空`);
  if (!data.blocks || data.blocks.length !== 4096) throw new Error(`section ${data.y} 的 blocks 必须 4096 项`);

  // 只保留实际出现的状态，保持首次出现顺序（与参考实现一致）。
  const lookup = new Map();
  const paletteIds = [];
  const indices = new Uint16Array(4096);
  for (let i = 0; i < 4096; i++) {
    const pi = data.blocks[i];
    if (pi >= data.paletteIds.length) throw new Error(`section ${data.y} 的方块索引越界`);
    const id = data.paletteIds[pi];
    let idx = lookup.get(id);
    if (idx === undefined) {
      idx = paletteIds.length;
      lookup.set(id, idx);
      paletteIds.push(id);
    }
    indices[i] = idx;
  }

  const palette = new NbtList(style === 'string' ? TagType.String : TagType.Compound);
  for (const id of paletteIds) {
    if (id < 0 || id >= table.size) throw new Error(`方块状态 id ${id} 不在 intern 表里`);
    palette.add(stateToNbt(table.get(id), style));
  }
  states.set('palette', palette);
  if (paletteIds.length === 1) states.delete('data');
  else states.set('data', new NbtLongArray(packStates(paletteIds.length, indices)));
}

/** 把 sections 写回区块 NBT：只重写 block_states，其余键原样保留。 */
export function encodeChunk(chunk, table = chunk.table) {
  const root = chunk.root;
  let sections = root.getList('sections');
  if (!sections) {
    if (chunk.sections.size === 0) return root;
    sections = new NbtList(TagType.Compound);
    root.set('sections', sections);
  }

  const existing = new Set();
  for (const t of sections) {
    if (!(t instanceof NbtCompound)) continue;
    const y = sectionY(t);
    existing.add(y);
    const data = chunk.sections.get(y);
    if (!data) continue;
    const states = t.getCompound('block_states') ?? new NbtCompound();
    writeStates(states, data, table, data.style ?? chunk.style);
    t.set('block_states', states);
  }

  for (const [y, data] of chunk.sections) {
    if (existing.has(y)) continue;
    if (y < -128 || y > 127) throw new Error(`section Y 超出 byte 范围: ${y}`);
    const sec = new NbtCompound();
    sec.set('Y', new NbtByte(y));
    const states = new NbtCompound();
    writeStates(states, data, table, chunk.style);
    sec.set('block_states', states);
    sections.add(sec);
  }

  // 方块实体视图写回根（调用方可能增删过）。
  const list = new NbtList(TagType.Compound);
  for (const tag of chunk.blockEntities.values()) list.add(tag);
  root.set('block_entities', list);
  return root;
}

/** 让游戏重算光照。 */
export function markLightDirty(root) {
  root.set('isLightOn', new NbtByte(0));
}

export { AIR, MC };
