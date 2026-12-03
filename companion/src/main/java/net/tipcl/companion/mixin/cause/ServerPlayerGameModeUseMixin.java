package net.tipcl.companion.mixin.cause;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

import net.minecraft.server.level.ServerPlayer;
import net.minecraft.server.level.ServerPlayerGameMode;
import net.minecraft.world.InteractionHand;
import net.minecraft.world.InteractionResult;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.level.Level;
import net.minecraft.world.phys.BlockHitResult;

import net.tipcl.companion.record.CauseContext;

@Mixin(ServerPlayerGameMode.class)
public abstract class ServerPlayerGameModeUseMixin {
    @Inject(method = "useItemOn", at = @At("HEAD"), require = 0)
    private void tipcl$beforeUseOn(ServerPlayer player, Level level, ItemStack stack,
                                   InteractionHand hand, BlockHitResult hitResult,
                                   CallbackInfoReturnable<InteractionResult> cir) {
        CauseContext.push(CauseContext.PLAYER_USE, player);
    }

    @Inject(method = "useItemOn", at = @At("RETURN"), require = 0)
    private void tipcl$afterUseOn(ServerPlayer player, Level level, ItemStack stack,
                                  InteractionHand hand, BlockHitResult hitResult,
                                  CallbackInfoReturnable<InteractionResult> cir) {
        CauseContext.pop();
    }
}
