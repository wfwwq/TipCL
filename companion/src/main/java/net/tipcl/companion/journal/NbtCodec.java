package net.tipcl.companion.journal;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;

import net.minecraft.nbt.CompoundTag;
import net.minecraft.nbt.NbtIo;

/** Uncompressed Minecraft binary NBT, as required by the journal contract. */
public final class NbtCodec {
    private NbtCodec() {
    }

    public static byte[] toBytes(CompoundTag tag) throws Exception {
        ByteArrayOutputStream bytes = new ByteArrayOutputStream(256);
        try (DataOutputStream output = new DataOutputStream(bytes)) {
            NbtIo.write(tag, output);
        }
        return bytes.toByteArray();
    }

    public static CompoundTag fromBytes(byte[] data) throws Exception {
        try (DataInputStream input = new DataInputStream(new ByteArrayInputStream(data))) {
            return NbtIo.read(input);
        }
    }
}
