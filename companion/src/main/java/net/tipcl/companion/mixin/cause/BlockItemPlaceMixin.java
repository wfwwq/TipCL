package net.tipcl.companion.mixin.cause;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.InteractionResult;
import net.minecraft.world.entity.player.Player;
import net.minecraft.world.item.BlockItem;
import net.minecraft.world.item.context.BlockPlaceContext;

import net.tipcl.companion.record.CauseContext;

@Mixin(BlockItem.class)
public abstract class BlockItemPlaceMixin {
    private static final ThreadLocal<Integer> TIPCL_DEPTH = ThreadLocal.withInitial(() -> 0);

    @Inject(method = "place", at = @At("HEAD"), require = 0)
    private void tipcl$beforePlace(BlockPlaceContext context,
                                   CallbackInfoReturnable<InteractionResult> cir) {
        Player player = context.getPlayer();
        if (player instanceof ServerPlayer serverPlayer) {
            CauseContext.push(CauseContext.PLAYER_PLACE, serverPlayer);
            TIPCL_DEPTH.set(TIPCL_DEPTH.get() + 1);
        }
    }

    @Inject(method = "place", at = @At("RETURN"), require = 0)
    private void tipcl$afterPlace(BlockPlaceContext context,
                                  CallbackInfoReturnable<InteractionResult> cir) {
        int depth = TIPCL_DEPTH.get();
        if (depth > 0) {
            TIPCL_DEPTH.set(depth - 1);
            CauseContext.pop();
        }
    }
}
