package net.tipcl.companion.mixin.cause;

import com.mojang.brigadier.ParseResults;

import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

import net.minecraft.commands.CommandSourceStack;
import net.minecraft.commands.Commands;

import net.tipcl.companion.record.CauseContext;

/**
 * Marks block changes made by /setblock, /fill, /clone, /execute and any other
 * command. The frame carries the executing player when there is one.
 */
@Mixin(Commands.class)
public abstract class CommandsCauseMixin {
    @Inject(
            method = "performCommand(Lcom/mojang/brigadier/ParseResults;Ljava/lang/String;)V",
            at = @At("HEAD"),
            require = 0
    )
    private void tipcl$beforeCommand(ParseResults<CommandSourceStack> parseResults, String command,
                                     CallbackInfo ci) {
        CommandSourceStack source = parseResults.getContext().getSource();
        CauseContext.push(CauseContext.COMMAND, source.getPlayer());
    }

    @Inject(
            method = "performCommand(Lcom/mojang/brigadier/ParseResults;Ljava/lang/String;)V",
            at = @At("RETURN"),
            require = 0
    )
    private void tipcl$afterCommand(ParseResults<CommandSourceStack> parseResults, String command,
                                    CallbackInfo ci) {
        CauseContext.pop();
    }
}
