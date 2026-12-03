package net.tipcl.companion.mixin;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

import net.minecraft.world.level.block.entity.BlockEntity;

import net.tipcl.companion.record.BlockEntityTracker;

/** Collects block entities that changed without a block-state change. */
@Mixin(BlockEntity.class)
public abstract class BlockEntitySetChangedMixin {
    @Inject(method = "setChanged", at = @At("HEAD"), require = 0)
    private void tipcl$setChanged(CallbackInfo ci) {
        BlockEntityTracker.markDirty((BlockEntity) (Object) this);
    }
}
