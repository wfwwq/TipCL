package net.tipcl.companion.mixin;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

import net.minecraft.core.BlockPos;
import net.minecraft.world.level.Level;
import net.minecraft.world.level.block.state.BlockState;

import net.tipcl.companion.record.Recorder;

/**
 * The primary recording point. In 1.21.1 {@code ServerLevel} does not override
 * {@code setBlock}; the server branch lives in {@code Level.setBlock}, so the
 * mixin targets {@code Level} and filters by {@code instanceof ServerLevel}.
 * The same descriptor as the vanilla 4-arg method is used on purpose: the
 * 3-arg overload delegates to it.
 */
@Mixin(Level.class)
public abstract class LevelSetBlockMixin {
    @Inject(
            method = "setBlock(Lnet/minecraft/core/BlockPos;Lnet/minecraft/world/level/block/state/BlockState;II)Z",
            at = @At("HEAD"),
            require = 0
    )
    private void tipcl$beforeSetBlock(BlockPos pos, BlockState state, int flags, int recursionLeft,
                                      CallbackInfoReturnable<Boolean> cir) {
        Recorder.beforeSetBlock((Level) (Object) this, pos);
    }

    @Inject(
            method = "setBlock(Lnet/minecraft/core/BlockPos;Lnet/minecraft/world/level/block/state/BlockState;II)Z",
            at = @At("RETURN"),
            require = 0
    )
    private void tipcl$afterSetBlock(BlockPos pos, BlockState state, int flags, int recursionLeft,
                                     CallbackInfoReturnable<Boolean> cir) {
        Recorder.afterSetBlock((Level) (Object) this, pos, Boolean.TRUE.equals(cir.getReturnValue()));
    }
}
