package net.tipcl.companion.gametest;

import java.util.ArrayList;
import java.util.List;

import net.minecraft.commands.CommandSource;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.network.chat.Component;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerPlayer;

/**
 * 捕获命令反馈的 {@link CommandSource}。权限分支的断言必须看玩家实际收到的文案，
 * 不能只看返回码，所以测试把 {@code CommandSourceStack} 的来源换成这个探针。
 */
final class CommandProbe implements CommandSource {
    private final List<String> messages = new ArrayList<>();

    static CommandSourceStack stack(MinecraftServer server, int permission,
                                    ServerPlayer player, CommandProbe probe) {
        CommandSourceStack stack = server.createCommandSourceStack()
                .withPermission(permission)
                .withSource(probe);
        return player == null ? stack : stack.withEntity(player);
    }

    @Override
    public void sendSystemMessage(Component component) {
        messages.add(component.getString());
    }

    @Override
    public boolean acceptsSuccess() {
        return true;
    }

    @Override
    public boolean acceptsFailure() {
        return true;
    }

    @Override
    public boolean shouldInformAdmins() {
        return false;
    }

    boolean saw(String text) {
        for (String message : messages) {
            if (message.contains(text)) {
                return true;
            }
        }
        return false;
    }

    String joined() {
        return String.join(" | ", messages);
    }
}
