using System;
using System.Collections.Generic;
using System.IO;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget
{
    /// <summary>종합툴 메뉴: 멀티툴과 같은 모양 (배너 + 아이콘 카드 목록 → 누르면 그 기능 창).</summary>
    public sealed partial class Plugin
    {
        private static readonly Dictionary<string, byte[]?> _png = new();
        private static byte[]? Png(string name)
        {
            if (_png.TryGetValue(name, out var b)) return b;
            try
            {
                using Stream? s = typeof(Plugin).Assembly.GetManifestResourceStream(name);
                if (s != null) { using var ms = new MemoryStream(); s.CopyTo(ms); b = ms.ToArray(); }
            }
            catch { }
            _png[name] = b;
            return b;
        }

        // 멀티툴과 같은 색 계산 (테마의 메뉴 색 기준)
        private ColorRgba MenuText() => _s.Theme.Colors.MenuText;
        private ColorRgba MenuMuted() => _s.Theme.Colors.MenuMuted;
        private static readonly ColorRgba StatusOn = new ColorRgba(0x5F / 255f, 0xD3 / 255f, 0x8D / 255f);
        private ColorRgba CardColor()
        {
            var m = _s.Theme.Colors;
            return Over(m.MenuAccent with { A = 0.08f }, Over(m.MenuText with { A = 0.06f }, m.MenuBackground));
        }
        private static ColorRgba Over(ColorRgba fg, ColorRgba bg) =>
            new ColorRgba(bg.R + (fg.R - bg.R) * fg.A, bg.G + (fg.G - bg.G) * fg.A, bg.B + (fg.B - bg.B) * fg.A, 1f);

        private HudElement IconBox(string png, float size) =>
            new CellElement(new RowElement(new HudElement[] { new ImageElement(() => Png(png), (int)size, (int)size) }, 0f, RowJustify.Center), size);

        private HudElement HubCard(string icon, Func<string> title, Func<string> status, Func<bool> on, Action open) =>
            new BubbleElement(new SelectableElement(new RowElement(new HudElement[]
            {
                IconBox(icon, 40f),
                new ColumnElement(new HudElement[]
                {
                    new TextElement(title, () => MenuText(), Emphasis: true, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
                    new TextElement(status, () => on() ? StatusOn : MenuMuted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
                }, 2f),
                new SpacerElement(),
                new TextElement(() => "›", () => MenuMuted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 18, 1, NoWrap: true) { Bold = true },
                new SpacerElement(2f, 48f),
            }, 10f, RowJustify.Left), () => open()))
            { FillColorFn = () => CardColor(), PaddingX = 0f, PaddingY = 0f };

        private void BuildHub()
        {
            var cards = new ColumnElement(new HudElement[]
            {
                HubCard("icon_extreme.png", () => L(Title),
                    () => !_auto ? L("자동 타겟 꺼짐") : InExtreme ? L("자동 타겟 동작 중") : L("자동 타겟 켜짐 · 극한 던전 대기"),
                    () => _auto, () => Show(_window)),
                HubCard("icon_field.png", () => L(FieldTitle),
                    () => !_hasAnchor ? L("자리 고정 안 됨") : !_anchorOn ? L("고정됨 · 복귀 꺼짐") : F("고정됨 · 엘리트 없으면 {0}초 뒤 복귀", WaitText()),
                    () => _hasAnchor && _anchorOn, () => Show(_fieldWindow)),
                HubCard("icon_life.png", () => L("생활 수익"), () => _life?.CardStatus() ?? "", () => false, () => _life?.Open()),
                HubCard("icon_guild.png", () => L("길드 납품"), () => _guild?.CardStatus() ?? "", () => false, () => _guild?.Open()),
            }, 8f);

            HudElement root = new ColumnElement(new HudElement[]
            {
                new RowElement(new HudElement[] { new ImageElement(() => Png("banner.png"), 416, 64) }, 0f, RowJustify.Center),
                UpdateRow(),
                UpdateNoteRow(),
                cards,
            }, 10f);

            _hub = _s.Windows.Register(new WindowRegistration(
                new WindowSpec("toolkit.hub", L(HubTitle),
                    new WindowRect(MathF.Min(2100f, (float)_s.Framework.ScreenWidth - 460f), 20f, 440f, 0f),
                    WindowCategory.Tools, WindowPanelStyle.GlassMenu)
                { Draggable = true, Closable = true, StartVisible = false, ShouldRender = () => _s.ClientState.Phase == GamePhase.World },
                root, null, null, () => _hub?.SetVisible(visible: false)));

            _launcher = _s.Launcher.Register(new LauncherEntry(HubTitle, Png("icon_toolkit.png"), null, () => Show(_hub))
            {
                Group = LauncherGroup.Plugin,
                TitleProvider = () => L(HubTitle),
                ShouldShow = () => _s.ClientState.Phase == GamePhase.World,
            });
        }

        private static void Show(IWindowControl? w)
        {
            try { w?.SetVisible(true); w?.BringToFront(); } catch { }
        }
    }
}
