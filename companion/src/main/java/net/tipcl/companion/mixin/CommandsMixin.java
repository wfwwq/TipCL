package net.tipcl.companion.mixin;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

import net.minecraft.commands.CommandBuildContext;
import net.minecraft.commands.Commands;

import net.tipcl.companion.Companion;
import net.tipcl.companion.rollback.TipclCommand;

/** Registers {@code /tipcl} without requiring Fabric API. */
@Mixin(Commands.class)
public abstract class CommandsMixin {
    @Inject(method = "<init>", at = @At("RETURN"), require = 0)
    private void tipcl$registerCommands(Commands.CommandSelection selection,
                                        CommandBuildContext buildContext, CallbackInfo ci) {
        try {
            TipclCommand.register(((Commands) (Object) this).getDispatcher());
        } catch (Throwable t) {
            Companion.fail(t);
        }
    }
}
