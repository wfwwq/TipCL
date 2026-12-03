package net.tipcl.companion.mixin.cause;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

import net.minecraft.world.level.Explosion;

import net.tipcl.companion.record.CauseContext;

/** Block destruction of an explosion (and the fire it may place). */
@Mixin(Explosion.class)
public abstract class ExplosionMixin {
    @Inject(method = "finalizeExplosion", at = @At("HEAD"), require = 0)
    private void tipcl$beforeFinalize(boolean spawnParticles, CallbackInfo ci) {
        CauseContext.push(CauseContext.EXPLOSION, (net.minecraft.server.level.ServerPlayer) null);
    }

    @Inject(method = "finalizeExplosion", at = @At("RETURN"), require = 0)
    private void tipcl$afterFinalize(boolean spawnParticles, CallbackInfo ci) {
        CauseContext.pop();
    }
}
