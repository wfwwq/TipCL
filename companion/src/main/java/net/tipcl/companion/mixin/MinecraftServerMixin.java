package net.tipcl.companion.mixin;

import java.util.function.BooleanSupplier;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

import net.minecraft.server.MinecraftServer;

import net.tipcl.companion.Companion;

/** Defers session initialisation to the first tick and owns heartbeat/shutdown. */
@Mixin(MinecraftServer.class)
public abstract class MinecraftServerMixin {
    @Inject(method = "tickServer", at = @At("HEAD"), require = 0)
    private void tipcl$tickStart(BooleanSupplier hasTimeLeft, CallbackInfo ci) {
        Companion.onServerTickStart((MinecraftServer) (Object) this);
    }

    @Inject(method = "tickServer", at = @At("RETURN"), require = 0)
    private void tipcl$tickEnd(BooleanSupplier hasTimeLeft, CallbackInfo ci) {
        Companion.onServerTickEnd((MinecraftServer) (Object) this);
    }

    @Inject(method = "stopServer", at = @At("HEAD"), require = 0)
    private void tipcl$stopServer(CallbackInfo ci) {
        Companion.shutdown((MinecraftServer) (Object) this, "normal");
    }
}
