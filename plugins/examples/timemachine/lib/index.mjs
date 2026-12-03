// 时光机插件的纯逻辑层入口。宿主插件直接 `require` / `import` 这个文件即可，
// 不依赖任何 npm 包（只用 node: 内置模块）。

export {
  TagType, NbtByte, NbtShort, NbtInt, NbtLong, NbtFloat, NbtDouble, NbtString,
  NbtByteArray, NbtIntArray, NbtLongArray, NbtCompound, NbtList,
  readNbt, writeNbt, readNbtGzip, writeNbtGzip, readNbtZlib, writeNbtZlib,
} from './nbt.mjs';

export {
  SECTOR_SIZE, COMPRESSION, parseRegionName, externalChunkPath, RegionFile,
  compress as compressRegionPayload, decompress as decompressRegionPayload,
} from './region.mjs';

export { decompressBlock as decompressLz4Block, decompress as decompressLz4, isLz4Framed } from './lz4.mjs';

export {
  AIR, MC, canonicalState, BlockStateTable, bitsFor, packStates, unpackStates,
  blockEntityKey, DecodedChunk, decodeChunk, encodeChunk, markLightDirty,
} from './chunk.mjs';

export {
  dimensionFromDir, modernDirOf, regionDirOf, regionDirs, enumerateWorldFiles,
  toPosix, sha256File, readLevelDat, SnapshotStore,
} from './snapshot.mjs';

export {
  parseRegionRel, diffFileSets, manifestFiles, diffWorld, diffManifests, clusterChanges,
} from './diff.mjs';

export {
  BlockCategory, CATEGORY_LABELS, classifyName, classify, representative,
  computeStats, applyStats, chineseName, nameOperation,
} from './naming.mjs';

export {
  ChunkMissingError, WorldReader, planRollback, backupWorld, listBackups,
  rollbackOperations, undoLastRollback,
} from './apply.mjs';

export { writeBlocks, fillBlocks, readBlock } from './edit.mjs';
