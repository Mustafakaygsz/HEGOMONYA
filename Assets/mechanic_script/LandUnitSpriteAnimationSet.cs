using System;
using UnityEngine;

public enum LandUnitMotion { Idle, Walk, Attack, Defend }

// One shared frame cache per visual owner. No per-soldier Animator or asset load.
public sealed class LandUnitSpriteAnimationSet : IDisposable
{
    const string ResourceRoot = "Icons/Units/Animated/";
    // Existing map directions: E, NE, N, NW, W, SW, S, SE.
    static readonly int[] SourceDirection = { 2, 1, 0, 7, 6, 5, 4, 3 };
    readonly Clip[] clips = new Clip[12];
    public Vector2 Pivot { get; private set; }

    sealed class Clip
    {
        public Sprite[] frames;
        public int count;
        public float fps;
        public bool loop;
    }

    [Serializable] sealed class Index
    {
        // JsonUtility populates these fields; absent values remain invalid for the load checks.
        public int frameSize = 0, stride = 0, padding = 0, columns = 0, rowsPerPage = 0;
        public float pivotX = 0, pivotY = 0;
        public Entry[] clips = null;
    }

    [Serializable] sealed class Entry
    {
        public int tier = 0, motion = 0, frameCount = 0, width = 0, height = 0;
        public float fps = 0;
        public bool loop = false;
        public string sheet = null;
        public string[] pages = null;
    }

    public static LandUnitSpriteAnimationSet Load(string resourceRoot = ResourceRoot)
    {
        TextAsset manifest = Resources.Load<TextAsset>(resourceRoot + "index");
        if (manifest == null) return null; // Existing icon-only packages remain usable.
        var bank = new LandUnitSpriteAnimationSet();
        try
        {
            Index data = JsonUtility.FromJson<Index>(manifest.text);
            if (data == null || data.clips == null || data.clips.Length != 12 ||
                (data.frameSize != 128 && data.frameSize != 256) || data.columns < 1 || data.padding < 0 ||
                data.stride < data.frameSize + data.padding * 2 ||
                data.pivotX < 0 || data.pivotX > 1 || data.pivotY < 0 || data.pivotY > 1)
                throw new InvalidOperationException("Invalid soldier sprite index.");
            bank.Pivot = new Vector2(data.pivotX, data.pivotY);
            foreach (Entry entry in data.clips)
            {
                if (entry == null || entry.tier < 1 || entry.tier > 3 || entry.motion < 0 || entry.motion > 3 ||
                    entry.frameCount < 1 || entry.fps <= 0 || string.IsNullOrEmpty(entry.sheet))
                    throw new InvalidOperationException("Invalid soldier clip metadata.");
                int slot = (entry.tier - 1) * 4 + entry.motion;
                if (bank.clips[slot] != null) throw new InvalidOperationException("Duplicate soldier clip.");
                int capacity = data.rowsPerPage > 0 ? data.columns * data.rowsPerPage : entry.frameCount * 8;
                string[] pageNames = entry.pages ?? new[] { entry.sheet };
                if (pageNames.Length != Mathf.CeilToInt(entry.frameCount * 8f / capacity))
                    throw new InvalidOperationException("Invalid soldier page count: " + entry.sheet);
                var textures = new Texture2D[pageNames.Length];
                for (int page = 0; page < textures.Length; page++)
                {
                    Texture2D texture = Resources.Load<Texture2D>(resourceRoot + pageNames[page]);
                    int cells = Mathf.Min(capacity, entry.frameCount * 8 - page * capacity);
                    int height = data.rowsPerPage > 0 ? Mathf.CeilToInt(cells / (float)data.columns) * data.stride : entry.height;
                    if (texture == null || texture.width != entry.width || texture.height != height)
                        throw new InvalidOperationException("Unit sheet missing or resized: " + pageNames[page] +
                            " expected " + entry.width + "x" + height + ", actual " +
                            (texture != null ? texture.width + "x" + texture.height : "missing"));
                    textures[page] = texture;
                }
                var clip = new Clip { count = entry.frameCount, fps = entry.fps, loop = entry.loop,
                    frames = new Sprite[entry.frameCount * 8] };
                bank.clips[slot] = clip;
                for (int direction = 0; direction < 8; direction++)
                for (int frame = 0; frame < entry.frameCount; frame++)
                {
                    int cell = SourceDirection[direction] * entry.frameCount + frame;
                    Texture2D texture = textures[cell / capacity];
                    cell %= capacity;
                    int x = cell % data.columns * data.stride + data.padding;
                    int y = texture.height - (cell / data.columns * data.stride + data.padding) - data.frameSize;
                    if (x + data.frameSize > texture.width || y < 0)
                        throw new InvalidOperationException("Soldier frame outside sheet: " + entry.sheet);
                    Sprite sprite = Sprite.Create(texture, new Rect(x, y, data.frameSize, data.frameSize),
                        bank.Pivot, data.frameSize, 0, SpriteMeshType.FullRect);
                    sprite.name = entry.sheet + "_" + direction + "_" + frame;
                    clip.frames[direction * entry.frameCount + frame] = sprite;
                }
            }
            return bank;
        }
        catch (Exception error)
        {
            bank.Dispose();
            Debug.LogError("[TroopLabelManager] Unit animation import failed at " + resourceRoot + ": " + error.Message);
            return null;
        }
    }

    public Sprite GetFrame(int tier, int direction, LandUnitMotion motion, float elapsed)
    {
        Clip clip = clips[(Mathf.Clamp(tier, 1, 3) - 1) * 4 + Mathf.Clamp((int)motion, 0, 3)];
        if (clip == null) return null;
        int frame = Mathf.FloorToInt(Mathf.Max(0, elapsed) * clip.fps);
        frame = clip.loop ? frame % clip.count : Mathf.Min(frame, clip.count - 1);
        return clip.frames[((direction % 8 + 8) % 8) * clip.count + frame];
    }

    public float Duration(int tier, LandUnitMotion motion)
    {
        Clip clip = clips[(Mathf.Clamp(tier, 1, 3) - 1) * 4 + Mathf.Clamp((int)motion, 0, 3)];
        return clip != null ? clip.count / clip.fps : 1f;
    }

    public void Dispose()
    {
        for (int slot = 0; slot < clips.Length; slot++)
        {
            Clip clip = clips[slot];
            if (clip == null) continue;
            foreach (Sprite sprite in clip.frames)
                if (sprite != null) UnityEngine.Object.Destroy(sprite);
            clips[slot] = null;
        }
    }
}
