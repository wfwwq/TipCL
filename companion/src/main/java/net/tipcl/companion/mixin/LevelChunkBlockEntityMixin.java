package net.tipcl.companion.mixin;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

import net.minecraft.world.level.block.entity.BlockEntity;
import net.minecraft.world.level.chunk.LevelChunk;

import net.tipcl.companion.record.BlockEntityTracker;

/** Seeds the NBT baseline when a block entity enters the world and drops it on unload. */
@Mixin(LevelChunk.class)
public abstract class LevelChunkBlockEntityMixin {
    @Inject(method = "addAndRegisterBlockEntity", at = @At("RETURN"), require = 0)
    private void tipcl$seedBlockEntity(BlockEntity blockEntity, CallbackInfo ci) {
        BlockEntityTracker.seed(blockEntity);
    }

    @Inject(method = "clearAllBlockEntities", at = @At("HEAD"), require = 0)
    private void tipcl$forgetBlockEntities(CallbackInfo ci) {
        BlockEntityTracker.forgetChunk((LevelChunk) (Object) this);
    }
}
