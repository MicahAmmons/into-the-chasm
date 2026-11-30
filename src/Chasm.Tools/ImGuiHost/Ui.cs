using ImGuiNET;
using Num = System.Numerics;

namespace Chasm.Tools.ImGuiHost;

/// <summary>Small helpers that give every tool the same clean look.</summary>
public static class Ui
{
    /// <summary>Width the eyedropper ("Pick") button takes after a colour box (leave this much room).</summary>
    public const float PickWidth = 46;

    /// <summary>
    /// A colour box with an eyedropper beside it: "Pick", then click anywhere in the window to copy
    /// the colour under the cursor (Esc or right-click cancels). Like Procreate's eyedropper.
    /// </summary>
    public static bool ColorEdit3(string id, ref Num.Vector3 col, ImGuiColorEditFlags flags = ImGuiColorEditFlags.None)
    {
        bool changed = ImGui.ColorEdit3(id, ref col, flags);
        ImGui.SameLine(0, 4);
        if (ImGui.Button("Pick" + id, new Num.Vector2(PickWidth - 4, 0))) Eyedropper.Start(id);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Eyedropper: click anywhere on the screen to copy that colour.\nEsc or right-click to cancel.");
        if (Eyedropper.TakeResult(id, out var picked)) { col = picked; changed = true; }
        return changed;
    }

    /// <summary><see cref="ColorEdit3"/> with transparency (a picked colour keeps the current transparency).</summary>
    public static bool ColorEdit4(string id, ref Num.Vector4 col, ImGuiColorEditFlags flags = ImGuiColorEditFlags.None)
    {
        bool changed = ImGui.ColorEdit4(id, ref col, flags);
        ImGui.SameLine(0, 4);
        if (ImGui.Button("Pick" + id, new Num.Vector2(PickWidth - 4, 0))) Eyedropper.Start(id);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Eyedropper: click anywhere on the screen to copy that colour.\nEsc or right-click to cancel.");
        if (Eyedropper.TakeResult(id, out var picked)) { col = new Num.Vector4(picked, col.W); changed = true; }
        return changed;
    }

    public static ImFontPtr HeaderFont;
    public static ImFontPtr TitleFont;

    public static readonly Num.Vector4 Accent = new(0.98f, 0.72f, 0.30f, 1f);
    public static readonly Num.Vector4 AccentDark = new(0.62f, 0.42f, 0.12f, 1f);
    public static readonly Num.Vector4 Muted = new(0.55f, 0.59f, 0.68f, 1f);
    public static readonly Num.Vector4 Good = new(0.45f, 0.88f, 0.55f, 1f);
    public static readonly Num.Vector4 Warn = new(1f, 0.66f, 0.36f, 1f);
    public static readonly Num.Vector4 Bad = new(1f, 0.45f, 0.42f, 1f);
    public static readonly Num.Vector4 Blue = new(0.45f, 0.65f, 1f, 1f);

    private static bool HasFont(ImFontPtr f) { unsafe { return f.NativePtr != null; } }

    /// <summary>A small caps-style section title with a thin rule under it.</summary>
    public static void Section(string text, bool first = false)
    {
        if (!first) ImGui.Dummy(new Num.Vector2(0, 4));
        if (HasFont(HeaderFont)) ImGui.PushFont(HeaderFont);
        Colored(Muted, text.ToUpperInvariant());
        if (HasFont(HeaderFont)) ImGui.PopFont();
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        dl.AddLine(p with { Y = p.Y - 2 }, new Num.Vector2(p.X + ImGui.GetContentRegionAvail().X, p.Y - 2), ImGui.GetColorU32(ImGuiCol.Separator));
        ImGui.Dummy(new Num.Vector2(0, 1));
    }

    public static void Title(string text)
    {
        if (HasFont(TitleFont)) ImGui.PushFont(TitleFont);
        ImGui.TextUnformatted(text);
        if (HasFont(TitleFont)) ImGui.PopFont();
    }

    /// <summary>A text box in the larger title font (tile name).</summary>
    public static bool TitleFontInput(string id, string hint, ref string value)
    {
        if (HasFont(TitleFont)) ImGui.PushFont(TitleFont);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Num.Vector4(0, 0, 0, 0));
        bool r = ImGui.InputTextWithHint(id, hint, ref value, 120);
        ImGui.PopStyleColor();
        if (HasFont(TitleFont)) ImGui.PopFont();
        return r;
    }

    /// <summary>Muted helper text that wraps to the panel width.</summary>
    public static void Hint(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Muted);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>A button in the accent colour (the main action on a panel, e.g. Save).</summary>
    public static bool AccentButton(string label, Num.Vector2 size = default)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, AccentDark);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Num.Vector4(0.78f, 0.54f, 0.18f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Accent);
        ImGui.PushStyleColor(ImGuiCol.Text, new Num.Vector4(1f, 0.97f, 0.9f, 1f));
        bool r = ImGui.Button(label, size);
        ImGui.PopStyleColor(4);
        return r;
    }

    /// <summary>A button that shows an on/off state (tools, panel pages).</summary>
    public static bool ToggleButton(string label, bool active, Num.Vector2 size, string? tooltip = null)
    {
        if (active)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, AccentDark);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Num.Vector4(0.78f, 0.54f, 0.18f, 1f));
            ImGui.PushStyleColor(ImGuiCol.Text, new Num.Vector4(1f, 0.97f, 0.9f, 1f));
        }
        bool r = ImGui.Button(label, size);
        if (active) ImGui.PopStyleColor(3);
        if (tooltip is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort | ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tooltip);
        return r;
    }

    /// <summary>A rounded "card" area (child window with a padded background).</summary>
    public static bool BeginCard(string id, float height = 0, Num.Vector4? bg = null)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, bg ?? new Num.Vector4(0.12f, 0.135f, 0.18f, 1f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Num.Vector2(10, 8));
        return ImGui.BeginChild(id, new Num.Vector2(0, height), ImGuiChildFlags.AutoResizeY | ImGuiChildFlags.AlwaysUseWindowPadding);
    }

    public static void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    /// <summary>Coloured text shown exactly as written (ImGui's TextColored treats '%' as a format code).</summary>
    public static void Colored(Num.Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    /// <summary>Coloured text that wraps to the panel width, shown exactly as written.</summary>
    public static void ColoredWrapped(Num.Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    /// <summary>A small coloured label like "unsaved" or "sketch".</summary>
    public static void Badge(string text, Num.Vector4 color)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var size = ImGui.CalcTextSize(text) + new Num.Vector2(12, 4);
        dl.AddRectFilled(p, p + size, ImGui.GetColorU32(color with { W = 0.18f }), 8);
        dl.AddRect(p, p + size, ImGui.GetColorU32(color with { W = 0.6f }), 8);
        ImGui.SetCursorScreenPos(p + new Num.Vector2(6, 2));
        Colored(color, text);
        ImGui.SetCursorScreenPos(p + new Num.Vector2(size.X + 6, 0));
        ImGui.Dummy(new Num.Vector2(0, size.Y));
    }

    /// <summary>Pulls the current window back inside the screen if it was moved or opened partly off it.</summary>
    public static void KeepOnScreen()
    {
        var display = ImGui.GetIO().DisplaySize;
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var clamped = new Num.Vector2(
            Math.Clamp(pos.X, 0, Math.Max(0, display.X - Math.Min(size.X, display.X))),
            Math.Clamp(pos.Y, 22, Math.Max(22, display.Y - Math.Min(size.Y, display.Y - 22))));
        if (clamped != pos) ImGui.SetWindowPos(clamped);
        if (size.X > display.X || size.Y > display.Y - 22)
            ImGui.SetWindowSize(new Num.Vector2(Math.Min(size.X, display.X), Math.Min(size.Y, display.Y - 22)));
    }

    /// <summary>Size for a new floating window that never exceeds the screen.</summary>
    public static Num.Vector2 FitSize(float w, float h)
    {
        var d = ImGui.GetIO().DisplaySize;
        return new Num.Vector2(Math.Min(w, d.X - 40), Math.Min(h, d.Y - 70));
    }
}

/// <summary>
/// The screen eyedropper behind <see cref="Ui.ColorEdit3"/>: while it's on, a see-through layer
/// covers the window (so clicks go to it, not to whatever is underneath), a swatch follows the
/// cursor showing the colour under it, left-click takes it, Esc or right-click cancels. The colour
/// is read from the finished frame (map and panels alike) after everything is drawn.
/// </summary>
public static class Eyedropper
{
    private static string? _for;
    private static string? _doneFor;
    private static Num.Vector3 _done;

    public static bool Active => _for is not null;
    /// <summary>The colour under the cursor (read after the last frame was drawn).</summary>
    public static Num.Vector3 Under { get; internal set; }

    public static void Start(string id) { _for = id; _doneFor = null; }

    public static void Cancel() => _for = null;

    public static bool TakeResult(string id, out Num.Vector3 col)
    {
        col = _done;
        if (_doneFor != id) return false;
        _doneFor = null;
        return true;
    }

    /// <summary>Called inside the ImGui frame: the layer, the swatch and the clicks.</summary>
    public static void Overlay()
    {
        if (_for is null) return;
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(Num.Vector2.Zero);
        ImGui.SetNextWindowSize(io.DisplaySize);
        ImGui.SetNextWindowFocus();
        ImGui.Begin("##eyedropper", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove);
        var m = io.MousePos;
        var dl = ImGui.GetForegroundDrawList();
        // The swatch sits off to the side of the cursor so it never covers the pixel being read.
        var at = m + new Num.Vector2(22, 22);
        if (at.X + 214 > io.DisplaySize.X) at.X = m.X - 236;
        if (at.Y + 64 > io.DisplaySize.Y) at.Y = m.Y - 86;
        uint col = ImGui.GetColorU32(new Num.Vector4(Under, 1));
        dl.AddRectFilled(at, at + new Num.Vector2(214, 64), ImGui.GetColorU32(new Num.Vector4(0.08f, 0.09f, 0.12f, 0.92f)), 6);
        dl.AddRectFilled(at + new Num.Vector2(8, 8), at + new Num.Vector2(56, 56), col, 4);
        dl.AddRect(at + new Num.Vector2(8, 8), at + new Num.Vector2(56, 56), 0xFFFFFFFF, 4);
        string hex = $"#{(int)(Under.X * 255):x2}{(int)(Under.Y * 255):x2}{(int)(Under.Z * 255):x2}";
        dl.AddText(at + new Num.Vector2(66, 10), 0xFFFFFFFF, hex);
        dl.AddText(at + new Num.Vector2(66, 32), 0xFFB0B4C0, "click: pick  Esc: cancel");
        // A small crosshair on the pixel.
        dl.AddCircle(m, 7, 0xFFFFFFFF, 16, 1.5f);
        dl.AddCircle(m, 8.5f, 0xFF000000, 16, 1f);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _done = Under; _doneFor = _for; _for = null; }
        else if (ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsKeyPressed(ImGuiKey.Escape)) _for = null;
        ImGui.End();
    }
}
