package net.tipcl.companion.mixin.cause;

import org.spongepowered.asm.mixin.Final;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.Shadow;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

import net.minecraft.core.BlockPos;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.server.level.ServerPlayerGameMode;

import net.tipcl.companion.record.CauseContext;

@Mixin(ServerPlayerGameMode.class)
public abstract class ServerPlayerGameModeDestroyMixin {
    @Shadow
    @Final
    protected ServerPlayer player;

    @Inject(method = "destroyBlock", at = @At("HEAD"), require = 0)
    private void tipcl$beforeDestroy(BlockPos pos, CallbackInfoReturnable<Boolean> cir) {
        CauseContext.push(CauseContext.PLAYER_BREAK, this.player);
    }

    @Inject(method = "destroyBlock", at = @At("RETURN"), require = 0)
    private void tipcl$afterDestroy(BlockPos pos, CallbackInfoReturnable<Boolean> cir) {
        CauseContext.pop();
    }
}
