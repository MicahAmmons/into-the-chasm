using Chasm.Game.Diagnostics;
using Microsoft.Xna.Framework.Graphics;

namespace Chasm.Game.Assets;

/// <summary>
/// Compiled shaders (content/shaders/game/&lt;name&gt;.mgfxo, built from the .fx next to them by the
/// Windows build). A missing or broken shader gives null (and a log line), never a crash, so the
/// game still runs and draws without the effect.
/// </summary>
public sealed class ShaderStore : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly string _folder;
    private readonly Dictionary<string, Effect?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _problems = new(StringComparer.OrdinalIgnoreCase);

    public ShaderStore(GraphicsDevice device, ContentPaths paths)
    {
        _device = device;
        _folder = Path.Combine(paths.Root, "shaders", "game");
    }

    public string PathOf(string name) => Path.Combine(_folder, name + ".mgfxo");

    /// <summary>The shader, or null if it isn't compiled yet or won't load (see <see cref="Problem"/>).</summary>
    public Effect? Get(string name)
    {
        if (_cache.TryGetValue(name, out var e)) return e;
        e = null;
        string path = PathOf(name);
        if (!File.Exists(path))
            _problems[name] = File.Exists(Path.ChangeExtension(path, ".fx"))
                ? "Not compiled yet: build the game on Windows (it compiles shaders), then commit the .mgfxo."
                : $"No shader called '{name}'.";
        else
        {
            try { e = new Effect(_device, File.ReadAllBytes(path)); _problems.Remove(name); }
            catch (Exception ex) { _problems[name] = $"Couldn't load: {ex.Message}"; Log.Write($"[shader] {name}: {ex}"); }
        }
        _cache[name] = e;
        return e;
    }

    /// <summary>Why <see cref="Get"/> gave null, if it did.</summary>
    public string? Problem(string name) => _problems.TryGetValue(name, out var p) ? p : null;

    /// <summary>Forget everything (picks up newly compiled shaders).</summary>
    public void Reload()
    {
        foreach (var e in _cache.Values) e?.Dispose();
        _cache.Clear();
        _problems.Clear();
    }

    public void Dispose() => Reload();
}
