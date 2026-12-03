import test from 'node:test';
import assert from 'node:assert/strict';
import { BlockStateTable } from '../lib/chunk.mjs';
import {
  BlockCategory, CATEGORY_LABELS, applyStats, chineseName, classify, classifyName,
  computeStats, nameOperation,
} from '../lib/naming.mjs';

const table = new BlockStateTable();
const air = table.air;
const id = (state) => table.intern(state);

test('命名：方块类别规则（精确优先、通配兜底、非 minecraft 归其它）', () => {
  assert.equal(classifyName('minecraft:oak_planks'), BlockCategory.Building);
  assert.equal(classifyName('minecraft:dark_oak_stairs'), BlockCategory.Building);
  assert.equal(classifyName('minecraft:glass_pane'), BlockCategory.Building);
  assert.equal(classifyName('minecraft:farmland'), BlockCategory.Farming);
  assert.equal(classifyName('minecraft:wheat'), BlockCategory.Farming);
  assert.equal(classifyName('minecraft:repeater'), BlockCategory.Redstone);
  assert.equal(classifyName('minecraft:oak_button'), BlockCategory.Redstone, '按钮是红石不是建筑');
  assert.equal(classifyName('minecraft:dirt'), BlockCategory.Terrain);
  assert.equal(classifyName('minecraft:diamond_ore'), BlockCategory.Terrain);
  assert.equal(classifyName('minecraft:torch'), BlockCategory.Decor);
  assert.equal(classifyName('minecraft:oak_door'), BlockCategory.Building);
  assert.equal(classifyName('minecraft:air'), BlockCategory.Other);
  assert.equal(classifyName('minecraft:water'), BlockCategory.Terrain);
  assert.equal(classifyName('mymod:weird_block'), BlockCategory.Other);
  assert.equal(classify(table, id('minecraft:oak_planks')), BlockCategory.Building);
  assert.equal(CATEGORY_LABELS[BlockCategory.Farming], '农业');
});

test('命名：中文名与回退到注册名', () => {
  assert.equal(chineseName('minecraft:oak_planks'), '橡木木板');
  assert.equal(chineseName('minecraft:unknown_thing'), 'unknown_thing');
  assert.equal(chineseName('mymod:thing'), 'mymod:thing');
  assert.equal(chineseName(''), null);
});

function change(before, after) {
  return { dimension: 'minecraft:overworld', x: 0, y: 0, z: 0, before: id(before), after: id(after) };
}

test('命名：统计放置/移除、主方块与类别平票优先级', () => {
  const changes = [];
  for (let i = 0; i < 5; i++) changes.push(change('minecraft:air', 'minecraft:oak_planks'));
  for (let i = 0; i < 5; i++) changes.push(change('minecraft:air', 'minecraft:dirt'));
  const s = computeStats(changes, table);
  assert.equal(s.placed, 10);
  assert.equal(s.removed, 0);
  assert.equal(s.counts.get(BlockCategory.Building), 5);
  assert.equal(s.counts.get(BlockCategory.Terrain), 5);
  assert.equal(s.category, BlockCategory.Building, '平票时建筑优先');
  assert.equal(s.top[0].name, 'minecraft:dirt', '数量相同按名字序数排序');

  const removed = computeStats([change('minecraft:oak_planks', 'minecraft:air')], table);
  assert.equal(removed.removed, 1);
  assert.equal(removed.placed, 0);
});

test('命名：操作名模板', () => {
  const make = (cat, changes, name = '') => applyStats({ id: 'x', name, changes }, table);

  const build = make(BlockCategory.Building, Array.from({ length: 400 }, () => change('minecraft:air', 'minecraft:oak_planks')));
  assert.equal(build.blockCount, 400);
  assert.equal(nameOperation(build, table), '建造 · 橡木木板为主 · 400 块');

  const farm = make(BlockCategory.Farming, Array.from({ length: 192 }, () => change('minecraft:air', 'minecraft:farmland')));
  assert.equal(nameOperation(farm, table), '农田 · 耕地 · 192 块');

  const removeHouse = make(BlockCategory.Building, Array.from({ length: 1203 }, () => change('minecraft:oak_planks', 'minecraft:air')));
  assert.equal(nameOperation(removeHouse, table), '拆除 · 1,203 块');

  const mine = make(BlockCategory.Terrain, [
    change('minecraft:dirt', 'minecraft:air'),
    change('minecraft:dirt', 'minecraft:air'),
    change('minecraft:air', 'minecraft:dirt'),
  ]);
  assert.equal(nameOperation(mine, table), '挖掘 · 3 块');

  const redstone = make(BlockCategory.Redstone, [change('minecraft:air', 'minecraft:repeater')]);
  assert.equal(nameOperation(redstone, table), '红石 · 中继器 · 1 块');

  const decor = make(BlockCategory.Decor, [change('minecraft:air', 'minecraft:lantern')]);
  assert.equal(nameOperation(decor, table), '布置 · 灯笼 · 1 块');

  const other = make(BlockCategory.Other, [change('minecraft:air', 'mymod:thing')]);
  assert.equal(nameOperation(other, table), '改动 · mymod:thing · 1 块');

  const zero = make(BlockCategory.Other, []);
  assert.equal(nameOperation(zero, table), '改动 · 0 块');
});

test('命名：已有名字（零散改动）原样保留；缺统计时按 changes 现算', () => {
  const changes = [change('minecraft:air', 'minecraft:oak_planks')];
  assert.equal(nameOperation({ name: '零散改动', changes }, table), '零散改动');
  const bare = { id: 'x', changes };
  assert.equal(nameOperation(bare, table), '建造 · 橡木木板为主 · 1 块');
});
