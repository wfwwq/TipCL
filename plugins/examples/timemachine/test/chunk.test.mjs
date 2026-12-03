import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {
  NbtByte, NbtCompound, NbtInt, NbtList, NbtLongArray, NbtString, TagType,
  readNbt, writeNbt,
} from '../lib/nbt.mjs';
import {
  BlockStateTable, bitsFor, canonicalState, decodeChunk, encodeChunk,
  packStates, unpackStates,
} from '../lib/chunk.mjs';
import { RegionFile } from '../lib/region.mjs';

const REAL_SAVE = process.env.TM_REAL_SAVE ?? path.join(os.homedir(), '.capy', 'work', 'tm-inst2', 'saves', 'tm2');
const AIR = 'minecraft:air';

function paletteChunk(paletteTags, blocks) {
  const states = new NbtCompound();
  states.set('palette', new NbtList(paletteTags[0].type, paletteTags));
  if (paletteTags.length > 1) states.set('data', new NbtLongArray(packStates(paletteTags.length, blocks)));
  const sec = new NbtCompound();
  sec.set('Y', new NbtByte(-4));
  sec.set('block_states', states);
  sec.set('biomes', new NbtList(TagType.String, [new NbtString('minecraft:plains')]));
  const root = new NbtCompound();
  root.set('DataVersion', new NbtInt(5023));
  root.set('Status', new NbtString('minecraft:full'));
  root.set('isLightOn', new NbtByte(1));
  root.set('sections', new NbtList(TagType.Compound, [sec]));
  root.set('block_entities', new NbtList(TagType.Compound, []));
  root.set('Heightmaps', new NbtCompound());
  return root;
}

function index(lx, ly, lz) {
  return ((ly & 15) << 8) | ((lz & 15) << 4) | (lx & 15);
}

test('chunk：位宽与长数组打包（1.18+ 不跨 long）', () => {
  assert.equal(bitsFor(1), 0);
  assert.equal(bitsFor(2), 4);
  assert.equal(bitsFor(4), 4);
  assert.equal(bitsFor(16), 4);
  assert.equal(bitsFor(17), 5);
  assert.equal(bitsFor(32), 5);
  assert.equal(bitsFor(33), 6);
  assert.equal(bitsFor(256), 8);

  const blocks = new Uint16Array(4096);
  for (let i = 0; i < blocks.length; i++) blocks[i] = i % 17;
  const packed = packStates(17, blocks);
  assert.equal(packed.length, Math.ceil(4096 / 12), '5 位时每个 long 装 12 个值');
  const back = unpackStates(packed, 17);
  assert.deepEqual([...back], [...blocks]);
});

test('chunk：26.3 字符串 palette 解码/编码往返', () => {
  const table = new BlockStateTable();
  const palette = [
    new NbtString(AIR),
    new NbtString('minecraft:oak_planks'),
    new NbtString('minecraft:oak_stairs[facing=north,half=bottom,shape=straight,waterlogged=false]'),
  ];
  const blocks = new Uint16Array(4096);
  for (let i = 0; i < 4096; i++) blocks[i] = i % 3;
  const root = paletteChunk(palette, blocks);

  const chunk = decodeChunk(root, table);
  assert.equal(chunk.style, 'string');
  assert.equal(chunk.dataVersion, 5023);
  assert.equal(table.get(chunk.getBlock(0, -64, 0)), AIR);
  assert.equal(table.get(chunk.getBlock(1, -64, 0)), 'minecraft:oak_planks');
  assert.match(table.get(chunk.getBlock(2, -64, 0)), /^minecraft:oak_stairs\[facing=north/);
  assert.equal(table.propOf(chunk.getBlock(2, -64, 0), 'half'), 'bottom');

  assert.equal(chunk.setBlock(5, -64, 5, table.intern('minecraft:stone')), undefined);
  assert.equal(table.get(chunk.getBlock(5, -64, 5)), 'minecraft:stone');
  assert.equal(table.get(chunk.getBlock(6, -64, 6)), AIR, '相邻坐标不受影响');

  encodeChunk(chunk, table);
  const again = decodeChunk(readNbt(writeNbt(root)), table);
  assert.equal(table.get(again.getBlock(5, -64, 5)), 'minecraft:stone');
  assert.equal(table.get(again.getBlock(1, -64, 0)), 'minecraft:oak_planks');
  const encodedPalette = again.root.getList('sections').get(0).getCompound('block_states').getList('palette');
  assert.ok(encodedPalette.get(0) instanceof NbtString, '编码应保持字符串 palette');
  assert.ok(again.root.getCompound('Heightmaps'), '未识别的键应保留');
});

test('chunk：{Name,Properties} 与 26.x {id,properties} 两种复合 palette 都能解码/写回原风格', () => {
  const table = new BlockStateTable();

  const nameStyle = new NbtCompound();
  nameStyle.set('Name', new NbtString('minecraft:oak_door'));
  const props = new NbtCompound();
  props.set('half', new NbtString('lower'));
  props.set('facing', new NbtString('east'));
  nameStyle.set('Properties', props);
  const blocksA = new Uint16Array(4096);
  blocksA[index(10, -64, 10)] = 1;
  const rootA = paletteChunk([new NbtCompound().set('Name', new NbtString(AIR)), nameStyle], blocksA);
  const chunkA = decodeChunk(rootA, table);
  assert.equal(chunkA.style, 'name');
  assert.equal(table.get(chunkA.getBlock(10, -64, 10)), 'minecraft:oak_door[facing=east,half=lower]');
  encodeChunk(chunkA, table);
  const paletteA = chunkA.root.getList('sections').get(0).getCompound('block_states').getList('palette');
  assert.ok(paletteA.get(1) instanceof NbtCompound && paletteA.get(1).getString('Name') === 'minecraft:oak_door');
  assert.equal(paletteA.get(1).getCompound('Properties').getString('half'), 'lower');

  const idStyle = new NbtCompound();
  idStyle.set('', new NbtString(AIR));
  const withProps = new NbtCompound();
  withProps.set('id', new NbtString('minecraft:chest'));
  const p2 = new NbtCompound();
  p2.set('facing', new NbtString('north'));
  withProps.set('properties', p2);
  const blocksB = new Uint16Array(4096);
  blocksB[index(3, -64, 3)] = 1;
  const rootB = paletteChunk([idStyle, withProps], blocksB);
  const chunkB = decodeChunk(rootB, table);
  assert.equal(chunkB.style, 'id');
  assert.equal(table.get(chunkB.getBlock(3, -64, 3)), 'minecraft:chest[facing=north]');
  encodeChunk(chunkB, table);
  const paletteB = chunkB.root.getList('sections').get(0).getCompound('block_states').getList('palette');
  assert.equal(paletteB.get(1).getString('id'), 'minecraft:chest');
  assert.equal(paletteB.get(1).getCompound('properties').getString('facing'), 'north');
  assert.ok(writeNbt(chunkB.root).length > 0);
});

test('chunk：跨 section 读写与新 section 创建（负 Y / 高 Y）', () => {
  const table = new BlockStateTable();
  const root = paletteChunk([new NbtString(AIR), new NbtString('minecraft:dirt')], new Uint16Array(4096).fill(1));
  const chunk = decodeChunk(root, table);
  assert.equal(table.get(chunk.getBlock(0, -64, 0)), 'minecraft:dirt');
  assert.equal(table.get(chunk.getBlock(0, -48, 0)), AIR, '没有 section 的位置返回空气');

  chunk.setBlock(15, 300, 15, table.intern('minecraft:glass'));
  assert.equal(chunk.sections.size, 2);
  assert.equal(table.get(chunk.getBlock(15, 300, 15)), 'minecraft:glass');
});

test('chunk：block_entities 按绝对坐标索引', () => {
  const table = new BlockStateTable();
  const root = paletteChunk([new NbtString(AIR)], new Uint16Array(4096));
  const be = new NbtCompound();
  be.set('id', new NbtString('minecraft:chest'));
  be.set('x', new NbtInt(106));
  be.set('y', new NbtInt(-59));
  be.set('z', new NbtInt(104));
  root.getList('block_entities').add(be);
  const chunk = decodeChunk(root, table);
  assert.equal(chunk.getBlockEntity(106, -59, 104).getString('id'), 'minecraft:chest');
  assert.equal(chunk.getBlockEntity(0, 0, 0), null);
});

test('真实 26.3 区块校准：palette 两种写法混用、房子与农田的数字对得上', (t) => {
  const file = path.join(REAL_SAVE, 'dimensions', 'minecraft', 'overworld', 'region', 'r.0.0.mca');
  if (!fs.existsSync(file)) {
    t.skip(`没有真实存档: ${file}`);
    return;
  }
  const table = new BlockStateTable();
  const region = RegionFile.open(file);
  try {
    const house = decodeChunk(readNbt(region.readChunkRaw(6, 6)), table);
    assert.equal(house.dataVersion, 5023);
    assert.equal(house.status, 'minecraft:full');
    assert.equal(house.style, 'string');
    assert.equal(house.sections.size, 24, '26.3 主世界 24 个 section（-64..319）');
    assert.equal(house.root.getByte('isLightOn'), 1);

    const counts = new Map();
    let blocks = 0;
    for (const sec of house.sections.values()) {
      for (let i = 0; i < 4096; i++) {
        const id = sec.paletteIds[sec.blocks[i]];
        if (id === table.air) continue;
        blocks += 1;
        const name = table.nameOf(id);
        counts.set(name, (counts.get(name) ?? 0) + 1);
      }
    }
    assert.equal(blocks, 1424);
    assert.equal(counts.get('minecraft:oak_planks'), 398);
    assert.equal(counts.get('minecraft:oak_door'), 1);
    assert.equal(counts.get('minecraft:chest'), 1);
    assert.equal(counts.get('minecraft:grass_block'), 218);

    const chest = house.getBlockEntity(106, -59, 104);
    assert.ok(chest, '箱子方块实体应解出来');
    assert.equal(chest.getString('id'), 'minecraft:chest');

    const farm = decodeChunk(readNbt(region.readChunkRaw(7, 6)), table);
    const farmCounts = new Map();
    for (const sec of farm.sections.values()) {
      for (let i = 0; i < 4096; i++) {
        const id = sec.paletteIds[sec.blocks[i]];
        if (id === table.air) continue;
        const name = table.nameOf(id);
        farmCounts.set(name, (farmCounts.get(name) ?? 0) + 1);
      }
    }
    assert.equal(farmCounts.get('minecraft:farmland'), 96);
    assert.equal(farmCounts.get('minecraft:wheat'), 96);

    // 同一份存档里两种 palette 写法混用：house 是字符串，farm 的 Y=-4 是 26.x 复合写法。
    const farmRoot = readNbt(region.readChunkRaw(7, 6));
    const farmChunk = decodeChunk(farmRoot, table);
    const farmSection = [...farmRoot.getList('sections')].find((s) => s.get('Y').value === -4);
    const farmPalette = farmSection.getCompound('block_states').getList('palette');
    assert.ok(farmPalette.get(0) instanceof NbtCompound, 'farm 的 Y=-4 应是复合 palette');
    assert.equal(farmPalette.get(0).getString(''), 'minecraft:bedrock');
    const wheatEntry = [...farmPalette].find((p) => p instanceof NbtCompound && p.getString('id') === 'minecraft:wheat');
    assert.equal(wheatEntry.getCompound('properties').getString('age'), '1');
    const wheatStates = farmChunk.sections.get(-4).paletteIds.map((id) => table.get(id));
    assert.ok(wheatStates.includes('minecraft:wheat[age=1]'), `小麦应解出 age 属性: ${wheatStates.filter((s) => s.startsWith('minecraft:wheat')).join(', ')}`);

    // 编码回内存：该 section 应保持复合写法，空气 section 仍是字符串。
    encodeChunk(farmChunk, table);
    const encodedSection = [...farmRoot.getList('sections')].find((s) => s.get('Y').value === -4);
    assert.ok(encodedSection.getCompound('block_states').getList('palette').get(0) instanceof NbtCompound, '编码后应保持复合 palette');
    const airSection = [...farmRoot.getList('sections')].find((s) => s.get('Y').value === 19);
    assert.ok(airSection.getCompound('block_states').getList('palette').get(0) instanceof NbtString, '空气 section 应保持字符串 palette');
  } finally {
    region.close();
  }
});
