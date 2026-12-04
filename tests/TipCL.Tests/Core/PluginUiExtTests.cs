// PLUGIN-UI-EXT 纯逻辑用例（2026-12-05）：PluginSlots / PluginSettingsSchema / PluginSettingsMenu。
// PluginUiExt.cs 两版内容一致，本文件也原样放在 windos/tests/TipCL. Tests/PluginUiExtTests.cs，两套单测各钉一遍。
// 不碰任何静态注册表，不需要 GlobalStateCollection。
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public class PluginUiExtTests
{
	private static List<object> L(params object[] items) => items.ToList();

	// ───────────────────────────── PluginSlots ─────────────────────────────

	[Fact]
	public void KnownSlotsMatchTheDocumentedTable()
	{
		string[] documented =
		{
			"titlebar", "launch.actions", "library.toolbar", "library.card", "instance.toolbar", "download.toolbar",
			"plugins.toolbar", "settings.toolbar", "saves.toolbar", "saves.world.row", "ai.input",
			"menu.library.card", "menu.plugins.card", "menu.world", "tray", "layout",
		};
		Assert.Equal(documented.OrderBy(s => s, StringComparer.Ordinal), PluginSlots.Known.OrderBy(s => s, StringComparer.Ordinal));
	}

	[Fact]
	public void NormalizeButtonFillsDefaultsAndDropsTheCallback()
	{
		PyDict d = PluginSlots.NormalizeButton(PyDict.Of("id", "  hi ", "slot", "launch.actions", "onClick", "fn", "icon", null));
		Assert.Equal("hi", d["id"]);
		Assert.Equal("launch.actions", d["slot"]);
		Assert.Equal("launch.actions", d["where"]);
		Assert.Equal("hi", d["label"]);
		Assert.Equal(PluginSlots.DefaultOrder, Convert.ToInt64(d["order"]));
		Assert.Equal(true, d["enabled"]);
		Assert.Equal(true, d["visible"]);
		Assert.Equal("", d["icon"]);
		Assert.False(d.ContainsKey("onClick"));
	}

	[Fact]
	public void NormalizeButtonMapsLegacyWhereAliases()
	{
		Assert.Equal("launch.actions", PluginSlots.NormalizeButton(PyDict.Of("id", "a", "where", "launch"))["slot"]);
		Assert.Equal("instance.toolbar", PluginSlots.NormalizeButton(PyDict.Of("id", "a", "where", "instance"))["slot"]);
		Assert. Equal("titlebar", PluginSlots.Normalize("titleBar"));
	}

	[Theory]
	[InlineData("nowhere")]
	[InlineData("launch.actions,titlebar")] // 一个按钮只挂一个位置（文档与此一致）
	public void NormalizeButtonRejectsUnknownSlots(string slot)
	{
		Assert.Throws<PluginSchemaException>(() => PluginSlots.NormalizeButton(PyDict.Of("id", "a", "slot", slot)));
	}

	[Fact]
	public void NormalizeButtonRequiresIdAndSlot()
	{
		Assert.Throws<PluginSchemaException>(() => PluginSlots. NormalizeButton(null));
		Assert.Throws<PluginSchemaException>(() => PluginSlots.NormalizeButton(PyDict.Of("slot", "titlebar")));
		Assert.Throws<PluginSchemaException>(() => PluginSlots.NormalizeButton(PyDict.Of("id", "a")));
	}

	[Fact]
	public void MatchesHonoursSlotAndVisibility()
	{
		PyDict b = PluginSlots.NormalizeButton(PyDict.Of("id", "a", "slot", "download.toolbar"));
		Assert.True(PluginSlots.Matches(b, "download.toolbar"));
		Assert.False(PluginSlots.Matches(b, "plugins.toolbar"));
		b["visible"] = false;
		Assert.False(PluginSlots.Matches(b, "download.toolbar"));
		Assert.False(PluginSlots.Matches(PyDict.Of("slot", "download.toolbar"), "download.toolbar"));
	}

	[Fact]
	public void ApplyPatchOnlyTouchesUpdatableFieldsAndLeavesTheOriginalAlone()
	{
		PyDict spec = PluginSlots.NormalizeButton(PyDict.Of("id", "a", "slot", "titlebar", "label", "old"));
		PyDict next = PluginSlots.ApplyPatch(spec, PyDict.Of("label", "new", "badge", "3", "id", "b", "slot", "tray"));
		Assert.Equal("new", next["label"]);
		Assert.Equal("3", next["badge"]);
		Assert.Equal("a", next["id"]);
		Assert.Equal("titlebar", next["slot"]);
		Assert.Equal("old", spec["label"]);
	}

	[Fact]
	public void MenuSlotsAreRecognised()
	{
		Assert.True(PluginSlots.IsMenu("menu.plugins.card"));
		Assert.True(PluginSlots.IsMenu("menu.library.card"));
		Assert.True(PluginSlots.IsMenu("tray"));
		Assert.False(PluginSlots.IsMenu("titlebar"));
		Assert.False(PluginSlots.IsMenu("layout"));
	}

	[Fact]
	public void WidgetRefRoundTrips()
	{
		string r = PluginSlots.WidgetRef("demo", "count");
		Assert.True(PluginSlots.TryParseWidgetRef(r, out string p, out string id));
		Assert.Equal(("demo", "count"), (p, id));
		Assert.False(PluginSlots.TryParseWidgetRef("/x", out _, out _));
		Assert.False(PluginSlots.TryParseWidgetRef("x/", out _, out _));
		Assert.False(PluginSlots.TryParseWidgetRef("nodelim", out _, out _));
	}

	// ───────────────────────────── PluginSettingsSchema ─────────────────────────────

	[Theory]
	[InlineData("boolean", "switch")]
	[InlineData("string", "text")]
	[InlineData("integer", "number")]
	[InlineData("dropdown", "select")]
	[InlineData("enum", "select")]
	[InlineData("Slider", "slider")]
	public void TypeAliasesNormalise(string raw, string want)
	{
		Assert.Equal(want, PluginSettingsSchema.NormalizeType(raw));
	}

	[Fact]
	public void UnknownFieldTypeAndMissingKeyAreRejected()
	{
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.NormalizeField(PyDict.Of("key", "a", "type", "colorwheel")));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.NormalizeField(PyDict.Of("type", "switch")));
		// label 不需要 key
		PluginSettingsSchema.NormalizeField(PyDict.Of("type", "label", "label", "说明"));
	}

	[Fact]
	public void CoerceSwitchAcceptsCommonSpellings()
	{
		PyDict f = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "on", "type", "switch"));
		Assert.Equal(true, PluginSettingsSchema.Coerce(f, "yes"));
		Assert.Equal(false, PluginSettingsSchema.Coerce(f, "off"));
		Assert.Equal(true, PluginSettingsSchema.Coerce(f, true));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, "maybe"));
	}

	[Fact]
	public void CoerceNumberChecksRangeAndInteger()
	{
		PyDict f = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "n", "type", "number", "min", 1, "max", 5, "integer", true));
		Assert.Equal(3L, PluginSettingsSchema.Coerce(f, "3"));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, 0));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, 6));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, 2.5));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, "abc"));
	}

	[Fact]
	public void CoerceTextFlattensNewlinesAndChecksLength()
	{
		PyDict f = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "t", "type", "text", "maxLength", 5));
		Assert.Equal("a b", PluginSettingsSchema.Coerce(f, "a\nb"));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, "123456"));
	}

	[Fact]
	public void CoerceSelectOnlyAcceptsDeclaredOptions()
	{
		PyDict f = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "m", "type", "select", "options", L("toast", "log")));
		Assert.Equal("log", PluginSettingsSchema.Coerce(f, "log"));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, "email"));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.NormalizeField(PyDict.Of("key", "m", "type", "select", "options", L())));
	}

	[Fact]
	public void SectionNeedsIdAndUniqueKeys()
	{
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.NormalizeSection(PyDict.Of("fields", L())));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.NormalizeSection(PyDict.Of("id", "g", "fields", L(
			PyDict.Of("key", "a", "type", "text"), PyDict.Of("key", "a", "type", "switch")))));
		PyDict s = PluginSettingsSchema.NormalizeSection(PyDict.Of("id", "g", "fields", L(PyDict.Of("key", "a", "type", "text"))));
		Assert.Equal("g", s["title"]);
	}

	[Fact]
	public void PageHasAFixedIdAndAcceptsBareFields()
	{
		PyDict p = PluginSettingsSchema. NormalizePage(PyDict.Of("id", "ignored", "fields", L(PyDict.Of("key", "a", "type", "text"))));
		Assert.Equal(PluginSettingsSchema.PageId, p["id"]);
		Assert.False(p.ContainsKey("fields"));
		Assert.Single(PluginSettingsSchema.FieldsOf(p));
		Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.NormalizePage(PyDict.Of("title", "空")));
	}

	[Fact]
	public void ValuesFallBackToDefaultsWhenStoredValueNoLongerFits()
	{
		PyDict s = PluginSettingsSchema.NormalizeSection(PyDict.Of("id", "g", "fields", L(
			PyDict.Of("key", "n", "type", "slider", "min", 1, "max", 5, "default", 2),
			PyDict.Of("key", "t", "type", "text", "default", "hi"),
			PyDict.Of("key", "go", "type", "button"))));
		PyDict v = PluginSettingsSchema.Values(new[] { s }, PyDict.Of("n", 99, "orphan", "kept"));
		Assert.Equal(2.0, Convert.ToDouble(v["n"]));
		Assert. Equal("hi", v["t"]);
		Assert.Equal("kept", v["orphan"]);
		Assert.False(v. ContainsKey("go"));
	}

	[Fact]
	public void RedactHidesPasswordValues()
	{
		PyDict s = PluginSettingsSchema.NormalizeSection(PyDict.Of("id", "g", "fields", L(
			PyDict.Of("key", "pw", "type", "password"), PyDict.Of("key", "empty", "type", "password"), PyDict.Of("key", "t", "type", "text"))));
		PyDict r = PluginSettingsSchema.Redact(new[] { s }, PyDict.Of("pw", "secret", "empty", "", "t", "plain"));
		Assert.Equal(PluginSettingsSchema.RedactedMark, r["pw"]);
		Assert.Equal("", r["empty"]);
		Assert.Equal("plain", r["t"]);
	}

	// ───────────────────────────── PluginSettingsMenu ─────────────────────────────

	[Fact]
	public void StandaloneSettingsOnlyWhenRunningAndRegistered()
	{
		var rows = new[] { ("demo", PluginSettingsMenu.SettingsPageKind), ("other", "page") };
		Assert.True(PluginSettingsMenu.ShowStandalone("demo", true, "running", rows));
		Assert.False(PluginSettingsMenu.ShowStandalone("demo", false, "running", rows));
		Assert.False(PluginSettingsMenu.ShowStandalone("demo", true, "stopped", rows));
		Assert.False(PluginSettingsMenu.ShowStandalone("other", true, "running", rows));
	}

	[Fact]
	public void SettingsNavNeedsASection()
	{
		Assert.True(PluginSettingsMenu.ShowSettingsNav(new[] { "page", PluginSettingsMenu. SettingsSectionKind }));
		Assert.False(PluginSettingsMenu.ShowSettingsNav(new[] { PluginSettingsMenu.SettingsPageKind }));
		Assert.False(PluginSettingsMenu.ShowSettingsNav(null));
	}

	[Fact]
	public void SectionsOrderByOrderThenPluginThenId()
	{
		var ordered = PluginSettingsMenu.OrderSections(new[]
		{
			("b", PyDict.Of("id", "x")),
			("a", PyDict.Of("id", "y")),
			("z", PyDict.Of("id", "first", "order", 1)),
			("a", PyDict.Of("id", "x")),
		});
		Assert.Equal(new[] { "z/first", "a/x", "a/y", "b/x" }, ordered.Select(s => s.plugin + "/" + Py.S(s.spec.Get("id"))));
	}
}
