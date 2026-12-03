package net.tipcl.companion.mixin;

import java.util.function.BooleanSupplier;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

import net.minecraft.server.level.ServerLevel;

import net.tipcl.companion.record.Recorder;

/** End of a dimension tick: flush dirty block entities for that level. */
@Mixin(ServerLevel.class)
public abstract class ServerLevelTickMixin {
    @Inject(method = "tick", at = @At("RETURN"), require = 0)
    private void tipcl$tickEnd(BooleanSupplier hasTimeLeft, CallbackInfo ci) {
        Recorder.onLevelTickEnd((ServerLevel) (Object) this);
    }
}
