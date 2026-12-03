package net.tipcl.companion.mixin;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

import net.minecraft.core.BlockPos;
import net.minecraft.world.level.Level;
import net.minecraft.world.level.block.state.BlockState;
import net.minecraft.world.level.chunk.LevelChunk;

import net.tipcl.companion.record.Recorder;

/**
 * Fallback for code that writes directly to a loaded chunk (bypassing
 * {@code Level.setBlock}). The recorder's thread-local depth guard prevents
 * double recording for the normal path.
 */
@Mixin(LevelChunk.class)
public abstract class LevelChunkSetBlockStateMixin {
    @Inject(
            method = "setBlockState(Lnet/minecraft/core/BlockPos;Lnet/minecraft/world/level/block/state/BlockState;Z)Lnet/minecraft/world/level/block/state/BlockState;",
            at = @At("HEAD"),
            require = 0
    )
    private void tipcl$beforeSetBlockState(BlockPos pos, BlockState state, boolean moving,
                                           CallbackInfoReturnable<BlockState> cir) {
        LevelChunk chunk = (LevelChunk) (Object) this;
        Recorder.beforeChunkSetBlock(chunk.getLevel(), pos);
    }

    @Inject(
            method = "setBlockState(Lnet/minecraft/core/BlockPos;Lnet/minecraft/world/level/block/state/BlockState;Z)Lnet/minecraft/world/level/block/state/BlockState;",
            at = @At("RETURN"),
            require = 0
    )
    private void tipcl$afterSetBlockState(BlockPos pos, BlockState state, boolean moving,
                                          CallbackInfoReturnable<BlockState> cir) {
        LevelChunk chunk = (LevelChunk) (Object) this;
        Level level = chunk.getLevel();
        Recorder.afterChunkSetBlock(level, pos, cir.getReturnValue(), level.getBlockState(pos));
    }
}
