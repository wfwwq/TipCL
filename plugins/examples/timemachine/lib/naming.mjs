// 方块类别与操作命名（纯本地模板，不依赖 AI）。
//
// 类别规则与 C# 参考实现（src/TipCL.Core/Launcher/Rollback/BlockCategories.cs）一致：
// 先查精确表，再按顺序匹通配；非 minecraft: 命名空间一律「其它」。
// 命名模板：
//   建造 · 橡木木板为主 · 412 块 / 拆除 · 1,203 块
//   农田 · 小麦 · 96 块 / 红石 · 中继器 · 12 块 / 地形 · 泥土 · 40 块
//   布置 · 灯笼 · 8 块 / 改动 · 石头 · 3 块

export const BlockCategory = Object.freeze({
  Other: 0,
  Building: 1,
  Farming: 2,
  Redstone: 3,
  Terrain: 4,
  Decor: 5,
});

export const CATEGORY_LABELS = Object.freeze({
  [BlockCategory.Other]: '其它',
  [BlockCategory.Building]: '建筑',
  [BlockCategory.Farming]: '农业',
  [BlockCategory.Redstone]: '红石',
  [BlockCategory.Terrain]: '地形',
  [BlockCategory.Decor]: '装饰',
});

const MC = 'minecraft:';
const EXACT = new Map();
const WILD = [];

function normalizePattern(pattern) {
  const p = pattern.trim();
  if (!p) return p;
  if (!p.includes(':') && !p.includes('*') && !p.includes('?')) return MC + p;
  return p;
}

function addRules(category, patterns) {
  for (const raw of patterns) {
    const p = normalizePattern(raw);
    if (p.includes('*') || p.includes('?')) WILD.push({ pattern: p, category });
    else EXACT.set(p, category);
  }
}

function wildcardMatch(name, pattern) {
  let ni = 0;
  let pi = 0;
  let star = -1;
  let mark = 0;
  while (ni < name.length) {
    if (pi < pattern.length && (pattern[pi] === name[ni] || pattern[pi] === '?')) {
      ni += 1; pi += 1;
    } else if (pi < pattern.length && pattern[pi] === '*') {
      star = pi++;
      mark = ni;
    } else if (star >= 0) {
      pi = star + 1;
      ni = ++mark;
    } else {
      return false;
    }
  }
  while (pi < pattern.length && pattern[pi] === '*') pi += 1;
  return pi === pattern.length;
}

// —— 内置规则（顺序即优先级）——

// 明确的非实体方块：必须排最前，防止被后面的通配吞掉。
addRules(BlockCategory.Other, [
  'air', 'cave_air', 'void_air', 'structure_void', 'barrier', 'light',
  'moving_piston', 'fire', 'soul_fire', 'end_portal', 'end_gateway', 'nether_portal_frame',
]);

// 红石：功能方块优先于建筑通配。
addRules(BlockCategory.Redstone, [
  'redstone_wire', 'redstone_torch', 'redstone_wall_torch', 'redstone_lamp',
  'redstone_block', 'repeater', 'comparator', 'observer', 'piston', 'sticky_piston',
  'piston_head', 'hopper', 'dropper', 'dispenser', 'lever', 'tripwire_hook', 'tripwire',
  'target', 'daylight_detector', 'sculk_sensor', 'calibrated_sculk_sensor',
  '*_rail', '*_button', '*_pressure_plate',
]);

// 农业：耕地、作物、水源、畜棚周边。
addRules(BlockCategory.Farming, [
  'farmland', 'wheat', 'carrots', 'potatoes', 'beetroots', 'nether_wart',
  'torchflower_crop', 'pitcher_crop', '*_crop', 'pumpkin', 'carved_pumpkin',
  'melon', 'melon_stem', 'pumpkin_stem', 'composter', 'sugar_cane',
  'sweet_berry_bush', 'cave_vines', 'cave_vines_plant', 'kelp', 'kelp_plant',
  'seagrass', 'tall_seagrass', 'cocoa', '*_sapling', 'hay_block',
  'chorus_flower', 'chorus_plant', 'bamboo', 'bamboo_sapling',
]);

// 装饰：花草、挂饰、灯具、家具。
addRules(BlockCategory.Decor, [
  'short_grass', 'grass', 'tall_grass', 'fern', 'large_fern', 'dead_bush', 'bush',
  '*_tulip', 'dandelion', 'poppy', 'blue_orchid', 'allium', 'azure_bluet',
  'oxeye_daisy', 'cornflower', 'lily_of_the_valley', 'wither_rose', 'torchflower',
  'pink_petals', 'sunflower', 'lilac', 'rose_bush', 'peony', 'spore_blossom',
  'vine', 'glow_lichen', 'hanging_roots',
  '*_carpet', '*_banner', '*_sign', '*_hanging_sign', '*_candle', '*_candle_cake',
  'lantern', 'soul_lantern', 'sea_lantern', 'glowstone', 'shroomlight',
  'torch', 'soul_torch', 'wall_torch', 'soul_wall_torch',
  'campfire', 'soul_campfire', 'flower_pot', 'painting', 'item_frame',
  'glow_item_frame', 'armor_stand', '*_head', '*_skull', '*_bed',
  'chest', 'trapped_chest', 'barrel', 'crafting_table', 'furnace', 'blast_furnace',
  'smoker', 'lectern', 'anvil', 'chipped_anvil', 'damaged_anvil', 'enchanting_table',
  'brewing_stand', 'cauldron', 'ladder', 'scaffolding', 'jukebox', 'note_block',
]);

// 建筑：木头、石头加工件、玻璃、羊毛、混凝土、砖、金属块。
addRules(BlockCategory.Building, [
  '*_planks', '*_log', '*_wood', '*_stem', '*_hyphae',
  '*_stairs', '*_slab', '*_wall', '*_fence', '*_fence_gate', '*_door', '*_trapdoor',
  'glass', 'glass_pane', '*_glass', '*_glass_pane',
  '*_wool', '*_concrete', '*_concrete_powder', '*_terracotta', '*_glazed_terracotta',
  'terracotta', 'bricks', '*_bricks', '*_tiles',
  'sandstone', '*_sandstone', 'smooth_stone', 'chiseled_stone_bricks',
  'polished_deepslate', 'deepslate_bricks', 'deepslate_tiles', 'chiseled_deepslate',
  'blackstone', 'polished_blackstone', 'polished_blackstone_bricks', 'chiseled_polished_blackstone',
  'gilded_blackstone', 'polished_basalt',
  'copper_block', '*_copper', '*_cut_copper', '*_copper_grate', '*_copper_bulb',
  'iron_block', 'iron_bars', 'gold_block', 'diamond_block', 'emerald_block',
  'netherite_block', 'lapis_block', 'coal_block',
  'quartz_block', 'chiseled_quartz_block', 'quartz_bricks', 'quartz_pillar', 'smooth_quartz',
  'prismarine', 'prismarine_bricks', 'dark_prismarine',
  'purpur_block', 'purpur_pillar', 'bookshelf', 'chiseled_bookshelf',
  'mud_bricks', 'packed_mud', 'dripstone_block',
]);

// 地形：自然方块与挖掘对象。放最后，前面没命中的自然方块落在这里。
addRules(BlockCategory.Terrain, [
  'dirt', 'grass_block', 'stone', 'cobblestone', 'mossy_cobblestone',
  'sand', 'red_sand', 'gravel', 'clay',
  'deepslate', 'cobbled_deepslate', 'tuff', 'calcite',
  'andesite', 'diorite', 'granite', 'basalt', 'smooth_basalt',
  'water', 'flowing_water', 'lava', 'flowing_lava',
  'snow', 'snow_block', 'powder_snow', 'ice', 'packed_ice', 'blue_ice',
  'bedrock', 'podzol', 'mycelium', 'coarse_dirt', 'rooted_dirt', 'dirt_path',
  'mud', 'moss_block', 'netherrack', 'soul_sand', 'soul_soil',
  'end_stone', 'obsidian', 'crying_obsidian', 'magma_block', 'ancient_debris',
  'amethyst_block', 'budding_amethyst', 'pointed_dripstone',
  'sculk', 'sculk_vein', 'sculk_catalyst', 'sculk_shrieker', 'sculk_spreader',
  '*_ore',
]);

/** 方块名（不含属性）→ 类别。 */
export function classifyName(name) {
  if (!name || !name.startsWith(MC)) return BlockCategory.Other;
  const exact = EXACT.get(name);
  if (exact !== undefined) return exact;
  for (const rule of WILD) {
    if (wildcardMatch(name, rule.pattern)) return rule.category;
  }
  return BlockCategory.Other;
}

/** 方块状态 id → 类别。 */
export function classify(table, stateId) {
  return classifyName(table.nameOf(stateId));
}

/** 代表方块：放置看 After，移除看 Before，替换看 After。 */
export function representative(change, air) {
  return change.after !== air ? change.after : change.before;
}

const TIE_RANK = {
  [BlockCategory.Building]: 0,
  [BlockCategory.Farming]: 1,
  [BlockCategory.Redstone]: 2,
  [BlockCategory.Terrain]: 3,
  [BlockCategory.Decor]: 4,
  [BlockCategory.Other]: 5,
};

/** 统计一个操作：放置/移除数、类别计数、占比最高的类别、前 5 种方块。 */
export function computeStats(changes, table) {
  const air = table.air;
  const counts = new Map();
  const names = new Map();
  let placed = 0;
  let removed = 0;
  for (const c of changes) {
    const rep = representative(c, air);
    const cat = classify(table, rep);
    counts.set(cat, (counts.get(cat) ?? 0) + 1);
    const name = table.nameOf(rep);
    names.set(name, (names.get(name) ?? 0) + 1);
    if (c.after !== air && c.before === air) placed += 1;
    else if (c.before !== air && c.after === air) removed += 1;
  }

  let category = BlockCategory.Other;
  let bestCount = -1;
  let bestRank = Number.MAX_SAFE_INTEGER;
  for (const [cat, n] of counts) {
    const rank = TIE_RANK[cat] ?? 5;
    if (n > bestCount || (n === bestCount && rank < bestRank)) {
      category = cat;
      bestCount = n;
      bestRank = rank;
    }
  }

  const top = [...names.entries()]
    .sort((a, b) => (b[1] - a[1]) || (a[0] < b[0] ? -1 : a[0] > b[0] ? 1 : 0))
    .slice(0, 5)
    .map(([name, count]) => ({ name, count }));

  return { placed, removed, counts, category, top };
}

/** 给操作填统计字段（保留原 Id / 名字 / 明细）。 */
export function applyStats(op, table) {
  const s = computeStats(op.changes, table);
  op.placed = s.placed;
  op.removed = s.removed;
  op.categoryCounts = s.counts;
  op.category = s.category;
  op.topBlocks = s.top;
  op.blockCount = op.changes.length;
  if (op.changes.length > 0) {
    let minX = Infinity, minY = Infinity, minZ = Infinity;
    let maxX = -Infinity, maxY = -Infinity, maxZ = -Infinity;
    for (const c of op.changes) {
      if (c.x < minX) minX = c.x;
      if (c.y < minY) minY = c.y;
      if (c.z < minZ) minZ = c.z;
      if (c.x > maxX) maxX = c.x;
      if (c.y > maxY) maxY = c.y;
      if (c.z > maxZ) maxZ = c.z;
    }
    op.minX = minX; op.minY = minY; op.minZ = minZ;
    op.maxX = maxX; op.maxY = maxY; op.maxZ = maxZ;
    op.dimension = op.changes[0].dimension;
  }
  return op;
}

const ZH = new Map(Object.entries({
  'minecraft:air': '空气',
  'minecraft:oak_planks': '橡木木板',
  'minecraft:spruce_planks': '云杉木板',
  'minecraft:birch_planks': '白桦木板',
  'minecraft:jungle_planks': '丛林木板',
  'minecraft:acacia_planks': '金合欢木板',
  'minecraft:dark_oak_planks': '深色橡木木板',
  'minecraft:cherry_planks': '樱花木板',
  'minecraft:bamboo_planks': '竹板',
  'minecraft:crimson_planks': '绯红木板',
  'minecraft:warped_planks': '诡异木板',
  'minecraft:oak_log': '橡木原木',
  'minecraft:spruce_log': '云杉原木',
  'minecraft:birch_log': '白桦原木',
  'minecraft:oak_stairs': '橡木楼梯',
  'minecraft:oak_slab': '橡木台阶',
  'minecraft:oak_door': '橡木门',
  'minecraft:oak_trapdoor': '橡木活板门',
  'minecraft:oak_fence': '橡木栅栏',
  'minecraft:glass': '玻璃',
  'minecraft:glass_pane': '玻璃板',
  'minecraft:dirt': '泥土',
  'minecraft:grass_block': '草方块',
  'minecraft:stone': '石头',
  'minecraft:cobblestone': '圆石',
  'minecraft:deepslate': '深板岩',
  'minecraft:sand': '沙子',
  'minecraft:gravel': '沙砾',
  'minecraft:water': '水',
  'minecraft:lava': '岩浆',
  'minecraft:snow': '雪',
  'minecraft:snow_block': '雪块',
  'minecraft:ice': '冰',
  'minecraft:clay': '黏土',
  'minecraft:bedrock': '基岩',
  'minecraft:obsidian': '黑曜石',
  'minecraft:netherrack': '下界岩',
  'minecraft:end_stone': '末地石',
  'minecraft:sandstone': '砂岩',
  'minecraft:farmland': '耕地',
  'minecraft:wheat': '小麦',
  'minecraft:carrots': '胡萝卜',
  'minecraft:potatoes': '马铃薯',
  'minecraft:beetroots': '甜菜根',
  'minecraft:pumpkin': '南瓜',
  'minecraft:melon': '西瓜',
  'minecraft:sugar_cane': '甘蔗',
  'minecraft:composter': '堆肥桶',
  'minecraft:hay_block': '干草捆',
  'minecraft:sweet_berry_bush': '甜浆果丛',
  'minecraft:redstone_wire': '红石线',
  'minecraft:redstone_torch': '红石火把',
  'minecraft:redstone_lamp': '红石灯',
  'minecraft:repeater': '中继器',
  'minecraft:comparator': '比较器',
  'minecraft:piston': '活塞',
  'minecraft:sticky_piston': '黏性活塞',
  'minecraft:piston_head': '活塞头',
  'minecraft:hopper': '漏斗',
  'minecraft:dropper': '投掷器',
  'minecraft:dispenser': '发射器',
  'minecraft:observer': '侦测器',
  'minecraft:lever': '拉杆',
  'minecraft:torch': '火把',
  'minecraft:lantern': '灯笼',
  'minecraft:sea_lantern': '海晶灯',
  'minecraft:glowstone': '萤石',
  'minecraft:white_wool': '白色羊毛',
  'minecraft:white_concrete': '白色混凝土',
  'minecraft:terracotta': '陶瓦',
  'minecraft:bricks': '砖块',
  'minecraft:stone_bricks': '石砖',
  'minecraft:deepslate_bricks': '深板岩砖',
  'minecraft:blackstone': '黑石',
  'minecraft:copper_block': '铜块',
  'minecraft:iron_block': '铁块',
  'minecraft:gold_block': '金块',
  'minecraft:coal_block': '煤炭块',
  'minecraft:diamond_block': '钻石块',
  'minecraft:emerald_block': '绿宝石块',
  'minecraft:chest': '箱子',
  'minecraft:trapped_chest': '陷阱箱',
  'minecraft:crafting_table': '工作台',
  'minecraft:furnace': '熔炉',
  'minecraft:bookshelf': '书架',
  'minecraft:white_bed': '白色床',
  'minecraft:nether_portal': '下界传送门',
}));

export function chineseName(name) {
  if (!name) return null;
  const zh = ZH.get(name);
  if (zh) return zh;
  const fallback = name.startsWith(MC) ? name.slice(MC.length) : name;
  return fallback || null;
}

function formatCount(n) {
  return String(n).replace(/\B(?=(\d{3})+(?!\d))/g, ',');
}

/**
 * 给操作起中文短名。op 已有 name 时原样返回（例如「零散改动」）。
 * op 需要 changes 或 blockCount + categoryCounts + topBlocks。
 */
export function nameOperation(op, table) {
  if (!op) return '改动 · 0 块';
  if (op.name) return op.name;
  const count = op.changes?.length ?? op.blockCount ?? 0;
  const number = formatCount(count);
  if (count === 0) return `改动 · ${number} 块`;

  const stats = op.changes?.length ? computeStats(op.changes, table) : null;
  const category = op.categoryCounts?.size ? op.category : (stats?.category ?? op.category ?? BlockCategory.Other);
  const primary = op.topBlocks?.length ? op.topBlocks[0].name : (stats?.top[0]?.name ?? '');
  let zh = chineseName(primary);
  if (zh === '空气') zh = null;
  const placed = stats?.placed ?? op.placed ?? 0;
  const removed = stats?.removed ?? op.removed ?? 0;

  switch (category) {
    case BlockCategory.Building:
      if (placed === 0 && removed > 0) return `拆除 · ${number} 块`;
      return zh ? `建造 · ${zh}为主 · ${number} 块` : `改动 · ${number} 块`;
    case BlockCategory.Farming:
      return zh ? `农田 · ${zh} · ${number} 块` : `改动 · ${number} 块`;
    case BlockCategory.Redstone:
      return zh ? `红石 · ${zh} · ${number} 块` : `改动 · ${number} 块`;
    case BlockCategory.Terrain:
      if (removed > placed) return `挖掘 · ${number} 块`;
      return zh ? `地形 · ${zh} · ${number} 块` : `改动 · ${number} 块`;
    case BlockCategory.Decor:
      return zh ? `布置 · ${zh} · ${number} 块` : `改动 · ${number} 块`;
    default:
      return zh ? `改动 · ${zh} · ${number} 块` : `改动 · ${number} 块`;
  }
}
