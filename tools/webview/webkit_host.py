#!/usr/bin/env python3
"""TipCL 内嵌网页辅助进程(GTK3 + WebKit2 4.1)。

由 TipCL.App 的 WebKitEmbed(NativeControlHost)拉起:同进程内建不引入任何
NuGet 包,构建机不需要 WebKit —— 只要有 python3-gi 和 libwebkit2gtk-4.1-0
就能在运行时使用(缺任何一项时 C# 侧走外置浏览器降级)。

协议:
  argv[1]  初始 URL
  argv[2]  初始宽(像素,可选)
  argv[3]  初始高(像素,可选)
  stdout   第一行 = 窗口 X11 window id(十进制),之后仅供调试
  stderr   WEBKIT-START / WEBKIT-DONE / WEBKIT-FAIL / WEBKIT-CONSOLE 事件
  stdin    resize W H | load URL | reload | focus | quit(逐行)
"""
import os
import sys
import urllib.parse

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
gi.require_version("WebKit2", "4.1")
gi.require_version("GdkX11", "3.0")
from gi.repository import Gdk, GdkX11, GLib, Gtk, WebKit2


def log(message):
    print(message, file=sys.stderr, flush=True)


def normalize_url(url):
    """WebKit 对未转义的 data: URL(空格、#、引号)会加载成空文档。

    只在 payload 明显没转义时整体转义;已经带 %XX 的 URL 原样使用。
    """
    if not url.startswith("data:") or "," not in url:
        return url
    head, payload = url.split(",", 1)
    if "%" in payload or not any(ch in payload for ch in " <>#\"'"):
        return url
    return head + "," + urllib.parse.quote(payload, safe="")


class WebKitHost:
    def __init__(self, url, width, height):
        self.url = normalize_url(url)
        self._stdin_buf = b""
        self._closed = False

        self.window = Gtk.Window(type=Gtk.WindowType.TOPLEVEL)
        self.window.set_decorated(False)
        self.window.set_resizable(True)
        self.window.set_skip_taskbar_hint(True)
        self.window.set_skip_pager_hint(True)
        self.window.set_position(Gtk.WindowPosition.NONE)
        self.window.set_default_size(max(1, width), max(1, height))
        # 先放到屏幕外再 show:主进程 reparent 前不会在用户桌面闪一下
        self.window.move(-10000, -10000)

        manager = WebKit2.UserContentManager()
        manager.register_script_message_handler("tipclLog")
        manager.connect("script-message-received::tipclLog", self._on_console)
        manager.add_script(
            WebKit2.UserScript.new(
                """
                (function () {
                  function send(level, args) {
                    try {
                      window.webkit.messageHandlers.tipclLog.postMessage(
                        level + ': ' + Array.prototype.map.call(args, String).join(' '));
                    } catch (e) { }
                  }
                  ['log', 'info', 'warn', 'error'].forEach(function (level) {
                    var orig = console[level].bind(console);
                    console[level] = function () { send(level, arguments); orig.apply(console, arguments); };
                  });
                  window.addEventListener('error', function (e) {
                    send('error', [e.message + ' @ ' + (e.filename || '') + ':' + (e.lineno || 0)]);
                  });
                  window.addEventListener('unhandledrejection', function (e) {
                    send('error', ['unhandled rejection: ' + e.reason]);
                  });
                })();
                """,
                WebKit2.UserContentInjectedFrames.ALL_FRAMES,
                WebKit2.UserScriptInjectionTime.START,
                None,
                None,
            )
        )

        self.web = WebKit2.WebView.new_with_user_content_manager(manager)
        self.web.set_hexpand(True)
        self.web.set_vexpand(True)
        self.web.set_can_focus(True)
        self.web.connect("load-changed", self._on_load_changed)
        self.web.connect("load-failed", self._on_load_failed)
        self.web.connect("web-process-terminated", self._on_web_process_terminated)
        self.window.add(self.web)

        self.window.connect("destroy", self._on_destroy)
        self.window.connect("focus-in-event", self._on_focus_in)
        self.window.connect("button-press-event", self._on_button_press)

        self.window.show_all()

        s = self.window.get_window()
        if s is None:
            raise RuntimeError("GTK window was not realized")
        self.xid = GdkX11.X11Window.get_xid(s)
        print(self.xid, flush=True)

        GLib.io_add_watch(sys.stdin.fileno(), GLib.IO_IN | GLib.IO_HUP, self._on_stdin)
        self.web.load_uri(self.url)

    # ---- WebKit 事件 -> stderr -------------------------------------------
    def _on_load_changed(self, web, event):
        if event == WebKit2.LoadEvent.STARTED:
            log("WEBKIT-START " + (web.get_uri() or ""))
        elif event == WebKit2.LoadEvent.FINISHED:
            log("WEBKIT-DONE " + (web.get_uri() or ""))

    def _on_load_failed(self, web, event, uri, error):
        log("WEBKIT-FAIL " + (uri or "") + " " + (error.message or "unknown load error"))
        return False

    def _on_web_process_terminated(self, web, reason):
        log("WEBKIT-FAIL web process terminated: " + str(reason))
        if not self._closed:
            Gtk.main_quit()

    def _on_console(self, manager, result):
        try:
            text = result.get_js_value().to_string()
        except Exception as exc:  # pragma: no cover - 防御:绑定异常不该拖垮宿主
            text = "(console message unreadable: %s)" % exc
        log("WEBKIT-CONSOLE " + text.replace("\n", "\\n"))

    # ---- 窗口/输入 -------------------------------------------------------
    def _on_focus_in(self, *_args):
        self.web.grab_focus()
        return False

    def _on_button_press(self, *_args):
        surface = self.window.get_window()
        if surface is not None:
            surface.focus(Gdk.CURRENT_TIME)
        self.web.grab_focus()
        return False

    def _on_destroy(self, *_args):
        self._closed = True
        Gtk.main_quit()

    # ---- stdin 指令 ------------------------------------------------------
    def _on_stdin(self, fd, condition):
        if condition & GLib.IO_HUP:
            self._closed = True
            Gtk.main_quit()
            return False
        try:
            chunk = os.read(fd, 4096)
        except OSError:
            chunk = b""
        if not chunk:
            self._closed = True
            Gtk.main_quit()
            return False
        self._stdin_buf += chunk
        while b"\n" in self._stdin_buf:
            line, self._stdin_buf = self._stdin_buf.split(b"\n", 1)
            self._handle(line.decode("utf-8", "replace").strip())
        return True

    def _handle(self, line):
        if not line:
            return
        command, _, rest = line.partition(" ")
        command = command.strip().lower()
        rest = rest.strip()
        if command == "resize":
            try:
                width, height = (max(1, int(v)) for v in rest.split()[:2])
            except (ValueError, TypeError):
                log("WEBKIT-CONSOLE resize: bad arguments: " + rest)
                return
            self.window.resize(width, height)
        elif command == "load" and rest:
            self.url = normalize_url(rest)
            self.web.load_uri(self.url)
        elif command == "reload":
            self.web.reload()
        elif command == "focus":
            self.web.grab_focus()
        elif command == "quit":
            self._closed = True
            Gtk.main_quit()
        else:
            log("WEBKIT-CONSOLE unknown command: " + line)


def main():
    if len(sys.argv) < 2:
        print("usage: webkit_host.py URL [WIDTH HEIGHT]", file=sys.stderr)
        return 2
    width = int(sys.argv[2]) if len(sys.argv) > 2 else 900
    height = int(sys.argv[3]) if len(sys.argv) > 3 else 600
    try:
        WebKitHost(sys.argv[1], width, height)
    except Exception as exc:
        log("WEBKIT-FAIL host init: " + str(exc))
        return 1
    Gtk.main()
    return 0


if __name__ == "__main__":
    sys.exit(main())
