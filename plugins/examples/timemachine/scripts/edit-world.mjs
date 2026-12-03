#!/usr/bin/env node
// 直接改存档方块的小命令行（验收 / 排障用）：
//   node scripts/edit-world.mjs <worldDir> fill  <dimension> <x1> <y1> <z1> <x2> <y2> <z2> <state>
//   node scripts/edit-world.mjs <worldDir> clear <dimension> <x1> <y1> <z1> <x2> <y2> <z2>
//   node scripts/edit-world.mjs <worldDir> set   <dimension> <x> <y> <z> <state>
//   node scripts/edit-world.mjs <worldDir> get   <dimension> <x> <y> <z>
// dimension 例：minecraft:overworld / minecraft:the_nether
import { fillBlocks, readBlock, writeBlocks } from '../lib/edit.mjs';

const [world, cmd, dimension, ...rest] = process.argv.slice(2);
function usage() {
  console.error('用法: node scripts/edit-world.mjs <worldDir> fill|clear|set|get ...（见文件头注释）');
  process.exit(2);
}
if (!world || !cmd || !dimension) usage();

const nums = rest.slice(0, cmd === 'set' ? 3 : cmd === 'get' ? 3 : 6).map(Number);
if (nums.some((n) => !Number.isInteger(n))) usage();

if (cmd === 'fill') {
  const state = rest[6];
  if (!state) usage();
  const r = fillBlocks(world, dimension, nums[0], nums[1], nums[2], nums[3], nums[4], nums[5], state);
  console.log(`fill ${state}: ${r.blocks} 块 / ${r.chunks} 个区块`);
} else if (cmd === 'clear') {
  const r = fillBlocks(world, dimension, nums[0], nums[1], nums[2], nums[3], nums[4], nums[5], 'minecraft:air');
  console.log(`clear: ${r.blocks} 块 / ${r.chunks} 个区块`);
} else if (cmd === 'set') {
  const state = rest[3];
  if (!state) usage();
  const r = writeBlocks(world, dimension, [{ x: nums[0], y: nums[1], z: nums[2], state }]);
  console.log(`set (${nums.join(',')}) = ${state}: ${r.blocks} 块`);
} else if (cmd === 'get') {
  console.log(readBlock(world, dimension, nums[0], nums[1], nums[2]));
} else {
  usage();
}
