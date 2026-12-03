package net.tipcl.companion.mixin.cause;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.InteractionHand;
import net.minecraft.world.InteractionResultHolder;
import net.minecraft.world.entity.player.Player;
import net.minecraft.world.item.BucketItem;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.level.Level;

import net.tipcl.companion.record.CauseContext;

@Mixin(BucketItem.class)
public abstract class BucketItemUseMixin {
    private static final ThreadLocal<Integer> TIPCL_DEPTH = ThreadLocal.withInitial(() -> 0);

    @Inject(method = "use", at = @At("HEAD"), require = 0)
    private void tipcl$beforeUse(Level level, Player player, InteractionHand hand,
                                 CallbackInfoReturnable<InteractionResultHolder<ItemStack>> cir) {
        if (player instanceof ServerPlayer serverPlayer) {
            CauseContext.push(CauseContext.PLAYER_BUCKET, serverPlayer);
            TIPCL_DEPTH.set(TIPCL_DEPTH.get() + 1);
        }
    }

    @Inject(method = "use", at = @At("RETURN"), require = 0)
    private void tipcl$afterUse(Level level, Player player, InteractionHand hand,
                                CallbackInfoReturnable<InteractionResultHolder<ItemStack>> cir) {
        int depth = TIPCL_DEPTH.get();
        if (depth > 0) {
            TIPCL_DEPTH.set(depth - 1);
            CauseContext.pop();
        }
    }
}
