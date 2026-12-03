import test from 'node:test';
import assert from 'node:assert/strict';
import {
  NbtByte, NbtByteArray, NbtCompound, NbtDouble, NbtFloat, NbtInt, NbtIntArray,
  NbtList, NbtLong, NbtLongArray, NbtShort, NbtString, TagType,
  readNbt, readNbtGzip, writeNbt, writeNbtGzip,
} from '../lib/nbt.mjs';

function sampleTree() {
  const root = new NbtCompound();
  root.set('byte', new NbtByte(-7));
  root.set('short', new NbtShort(-30000));
  root.set('int', new NbtInt(123456789));
  root.set('long', new NbtLong(9223372036854775807n));
  root.set('longNeg', new NbtLong(-9223372036854775808n));
  root.set('float', new NbtFloat(1.5));
  root.set('double', new NbtDouble(-2.25e-10));
  root.set('string', new NbtString('你好，Minecraft'));
  root.set('bytes', new NbtByteArray(Buffer.from([0, 1, 127, 128, 255])));
  root.set('ints', new NbtIntArray(Int32Array.from([-1, 0, 2147483647, -2147483648])));
  root.set('longs', new NbtLongArray(BigInt64Array.from([-1n, 0n, 123n])));
  const list = new NbtList(TagType.Int, [new NbtInt(3), new NbtInt(4), new NbtInt(5)]);
  root.set('list', list);
  root.set('emptyList', new NbtList(TagType.String, []));
  const inner = new NbtCompound();
  inner.set('name', new NbtString('nested'));
  inner.set('value', new NbtDouble(0.1));
  root.set('compound', inner);
  return root;
}

test('NBT 全类型：写→读→写逐字节一致，值/类型/键序都保留', () => {
  const root = sampleTree();
  const bytes = writeNbt(root);
  const parsed = readNbt(bytes);
  const bytes2 = writeNbt(parsed);
  assert.ok(bytes.equals(bytes2), '两次写出应逐字节一致');
  assert.deepEqual([...parsed.keys()], [...root.keys()], '键的插入顺序应保留');
  assert.equal(parsed.get('byte').value, -7);
  assert.equal(parsed.get('short').value, -30000);
  assert.equal(parsed.get('int').value, 123456789);
  assert.equal(parsed.get('long').value, 9223372036854775807n);
  assert.equal(parsed.get('longNeg').value, -9223372036854775808n);
  assert.equal(parsed.get('float').value, 1.5);
  assert.equal(parsed.get('double').value, -2.25e-10);
  assert.equal(parsed.get('string').value, '你好，Minecraft');
  assert.deepEqual([...parsed.get('bytes').value], [0, 1, 127, 128, 255]);
  assert.deepEqual([...parsed.get('ints').value], [-1, 0, 2147483647, -2147483648]);
  assert.deepEqual([...parsed.get('longs').value], [-1n, 0n, 123n]);
  assert.equal(parsed.get('list').elementType, TagType.Int);
  assert.deepEqual(parsed.get('list').items.map((t) => t.value), [3, 4, 5]);
  assert.equal(parsed.get('emptyList').elementType, TagType.String);
  assert.equal(parsed.get('emptyList').length, 0);
  assert.equal(parsed.getCompound('compound').getString('name'), 'nested');
});

test('NBT 字符串是 Java Modified UTF-8（NUL 与增补平面）', () => {
  const root = new NbtCompound();
  root.set('nul', new NbtString('a\u0000b'));
  root.set('emoji', new NbtString('🐱'));
  const bytes = writeNbt(root);
  // "a\u0000b" 的 NUL 写成 C0 80，长度是 4 不是 3。
  const at = bytes.indexOf(Buffer.from([0x61, 0xc0, 0x80, 0x62]));
  assert.ok(at > 2, '应能找到 C0 80 编码');
  assert.equal(bytes.readUInt16BE(at - 2), 4);
  const parsed = readNbt(bytes);
  assert.equal(parsed.get('nul').value, 'a\u0000b');
  assert.equal(parsed.get('emoji').value, '🐱');
});

test('NBT 根必须是 Compound，截断数据报错', () => {
  assert.throws(() => readNbt(Buffer.from([1, 0, 0, 0])), /根标签必须是 Compound/);
  const bytes = writeNbt(sampleTree());
  assert.throws(() => readNbt(bytes.subarray(0, bytes.length - 3)), /越界/);
});

test('NBT gzip 包装往返', () => {
  const root = sampleTree();
  const gz = writeNbtGzip(root);
  assert.equal(gz[0], 0x1f);
  assert.equal(gz[1], 0x8b);
  const parsed = readNbtGzip(gz);
  assert.ok(writeNbt(parsed).equals(writeNbt(root)));
});

test('NBT 重复键：位置不变、取最后一次赋值', () => {
  const root = new NbtCompound();
  root.set('a', new NbtInt(1));
  root.set('b', new NbtInt(2));
  root.set('a', new NbtInt(3));
  assert.deepEqual([...root.keys()], ['a', 'b']);
  const parsed = readNbt(writeNbt(root));
  assert.equal(parsed.getInt('a'), 3);
  assert.deepEqual([...parsed.keys()], ['a', 'b']);
});
