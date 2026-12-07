using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Hegomonya.HexWorld
{
    [Serializable]
    public class HexCountryMeta
    {
        public int owner_idx;
        public string tag;
        public string name;
        public string primary_color;
        public int region_count;
        public int capital_region_id;
        public float center_lat;
        public float center_lon;
    }

    [Serializable]
    public class HexProjectionMeta
    {
        public float lon_min = -180f;
        public float lon_max = 180f;
        public float lat_bottom = -58f;
        public float lat_top = 75f;
    }

    [Serializable]
    public class HexWorldMeta
    {
        public int cols;
        public int rows;
        public int total_regions;
        public HexProjectionMeta projection;
        public HexCountryMeta[] countries;
    }

    public struct HexCellRecord
    {
        public ushort regionId;
        public byte ownerIdx;
        public byte terrain;
        public float lat;
        public float lon;
    }

    public sealed class HexRegionRuntime
    {
        public int regionId;
        public bool isLand;
        public byte ownerIdx;
        public byte terrain;
        public float lat;
        public float lon;
        public readonly List<int> cellIds = new List<int>(8);
    }

    /// <summary>
    /// Single source of truth for both 3D Globe and 2D Hex Map.
    /// Updating OwnerTexture reflects conquests on both views simultaneously.
    /// </summary>
    public sealed class HexWorldData : IDisposable
    {
        public const string DefaultResourceFolder = "Data/HexWorld";

        public HexWorldMeta Meta { get; private set; }
        public int Cols { get; private set; }
        public int Rows { get; private set; }
        public float LatBottom { get; private set; } = -58f;
        public float LatTop { get; private set; } = 75f;
        public float LonMin { get; private set; } = -180f;
        public float LonMax { get; private set; } = 180f;

        public HexCellRecord[] Cells { get; private set; }
        public HexRegionRuntime[] Regions { get; private set; }
        public Dictionary<int, HexCountryMeta> CountryByOwnerIdx { get; } = new Dictionary<int, HexCountryMeta>();

        public Texture2D OwnerTexture { get; private set; }
        public Texture2D RegionTexture { get; private set; }
        public Texture2D PaletteTexture { get; private set; }
        public Texture2D TurkeyOwnerTexture { get; private set; }
        public Texture2D TurkeyRegionTexture { get; private set; }
        public Vector4 TurkeyGrid { get; private set; }
        public Vector4 TurkeyRect { get; private set; }

        private Color32[] ownerPixels;
        private Color32[] turkeyOwnerPixels;
        private ushort[] turkeyRegions;
        public bool IsLoaded => Meta != null && Cells != null && OwnerTexture != null;

        public bool LoadFromResources(string folder = DefaultResourceFolder)
        {
            TextAsset metaAsset = Resources.Load<TextAsset>(folder + "/hex_world_meta");
            TextAsset binAsset = Resources.Load<TextAsset>(folder + "/hex_cells");
            if (metaAsset == null || binAsset == null)
            {
                Debug.LogError("[HexWorldData] Missing hex_world_meta or hex_cells under Resources/" + folder);
                return false;
            }

            Meta = JsonUtility.FromJson<HexWorldMeta>(metaAsset.text);
            if (Meta == null || Meta.cols <= 0 || Meta.rows <= 0) return false;

            Cols = Meta.cols;
            Rows = Meta.rows;
            if (Meta.projection != null)
            {
                LatBottom = Meta.projection.lat_bottom;
                LatTop = Meta.projection.lat_top;
                LonMin = Meta.projection.lon_min;
                LonMax = Meta.projection.lon_max;
            }

            CountryByOwnerIdx.Clear();
            if (Meta.countries != null)
            {
                foreach (HexCountryMeta c in Meta.countries)
                    if (c != null) CountryByOwnerIdx[c.owner_idx] = c;
            }

            if (!ParseBinaryCells(binAsset.bytes)) return false;
            BuildRegionsAndTextures();
            // Turkey uses the same hex grid as every other country.
            return true;
        }

        private void LoadTurkeyDetail(TextAsset asset)
        {
            if (asset == null) return;
            byte[] bytes = asset.bytes;
            if (bytes.Length < 16) { Debug.LogWarning("[HexWorld] Invalid Turkey detail header."); return; }
            using (var reader = new BinaryReader(new MemoryStream(bytes)))
            {
                string magic = new string(reader.ReadChars(4));
                int cols = reader.ReadUInt16(), rows = reader.ReadUInt16();
                int x = reader.ReadUInt16(), y = reader.ReadUInt16();
                int width = reader.ReadUInt16(), height = reader.ReadUInt16();
                int count = width * height;
                if (magic != "HXT1" || cols != Cols * 7 || rows != Rows * 7 || count <= 0 ||
                    x + width > cols || y + height > rows || bytes.Length != 16 + count * 3)
                { Debug.LogWarning("[HexWorld] Turkey detail does not match the world grid."); return; }
                var ids = new ushort[count];
                var owners = new Color32[count];
                var regions = new Color32[count];
                for (int i = 0; i < count; i++)
                {
                    ushort id = reader.ReadUInt16();
                    byte active = reader.ReadByte();
                    if (active != 0 && active != 255)
                    { Debug.LogWarning("[HexWorld] Turkey detail has an invalid activation mask."); return; }
                    if (id >= Regions.Length || Regions[id] == null)
                    { Debug.LogWarning("[HexWorld] Turkey detail has an unknown region."); return; }
                    HexRegionRuntime region = Regions[id];
                    ids[i] = id;
                    owners[i] = new Color32(region.ownerIdx, region.terrain, region.isLand ? (byte)255 : (byte)0, active);
                    int n = region.cellIds.Count;
                    regions[i] = new Color32((byte)id, (byte)(id >> 8), n >= 20 ? (byte)200 : n >= 3 ? (byte)100 : (byte)0, 255);
                }
                turkeyRegions = ids;
                turkeyOwnerPixels = owners;
                TurkeyGrid = new Vector4(cols, rows, 0, 0);
                TurkeyRect = new Vector4(x, y, width, height);
                TurkeyOwnerTexture = CreatePointTex(width, height, owners, true, false);
                TurkeyRegionTexture = CreatePointTex(width, height, regions, true, false);
            }
        }

        private bool ParseBinaryCells(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 16) return false;
            using (var br = new BinaryReader(new MemoryStream(bytes)))
            {
                string magic = new string(br.ReadChars(4));
                if (magic != "HXW3" && magic != "HXW2") return false;
                Cols = br.ReadUInt16();
                Rows = br.ReadUInt16();
                LatBottom = br.ReadSingle();
                LatTop = br.ReadSingle();

                Cells = new HexCellRecord[Cols * Rows];
                for (int i = 0; i < Cells.Length; i++)
                {
                    Cells[i] = new HexCellRecord
                    {
                        regionId = br.ReadUInt16(),
                        ownerIdx = br.ReadByte(),
                        terrain = br.ReadByte(),
                        lat = br.ReadSingle(),
                        lon = br.ReadSingle(),
                    };
                }
            }
            return true;
        }

        private void BuildRegionsAndTextures()
        {
            int maxRid = 0;
            for (int i = 0; i < Cells.Length; i++)
                if (Cells[i].regionId > maxRid) maxRid = Cells[i].regionId;

            int count = maxRid + 1;
            Regions = new HexRegionRuntime[count];
            double[] latSum = new double[count], sinLon = new double[count], cosLon = new double[count];

            for (int i = 0; i < Cells.Length; i++)
            {
                HexCellRecord c = Cells[i];
                HexRegionRuntime reg = Regions[c.regionId] ?? (Regions[c.regionId] = new HexRegionRuntime
                {
                    regionId = c.regionId,
                    isLand = c.terrain >= 2,
                    ownerIdx = c.ownerIdx,
                    terrain = c.terrain,
                });
                reg.cellIds.Add(i);
                latSum[c.regionId] += c.lat;
                double rad = c.lon * Mathf.Deg2Rad;
                sinLon[c.regionId] += Math.Sin(rad);
                cosLon[c.regionId] += Math.Cos(rad);
            }

            for (int r = 0; r < count; r++)
            {
                HexRegionRuntime reg = Regions[r];
                if (reg == null || reg.cellIds.Count == 0) continue;
                reg.lat = (float)(latSum[r] / reg.cellIds.Count);
                reg.lon = (float)(Math.Atan2(sinLon[r], cosLon[r]) * Mathf.Rad2Deg);
            }

            ownerPixels = new Color32[Cols * Rows];
            Color32[] regionPixels = new Color32[Cols * Rows];
            for (int i = 0; i < Cells.Length; i++)
            {
                HexCellRecord c = Cells[i];
                ownerPixels[i] = new Color32(c.ownerIdx, c.terrain, c.terrain >= 2 ? (byte)255 : (byte)0, 255);
                int n = Regions[c.regionId] != null ? Regions[c.regionId].cellIds.Count : 1;
                byte tier = n >= 20 ? (byte)200 : (n >= 3 ? (byte)100 : (byte)0);
                regionPixels[i] = new Color32((byte)(c.regionId & 0xFF), (byte)(c.regionId >> 8), tier, 255);
            }

            Color32[] palettePixels = new Color32[256];
            palettePixels[0] = new Color32(20, 48, 84, 255);
            for (int i = 1; i < 256; i++) palettePixels[i] = new Color32(130, 170, 120, 255);
            if (Meta.countries != null)
            {
                foreach (HexCountryMeta c in Meta.countries)
                    if (c != null && c.owner_idx > 0 && c.owner_idx < 256 && ColorUtility.TryParseHtmlString(c.primary_color, out Color col))
                        palettePixels[c.owner_idx] = (Color32)col;
            }

            OwnerTexture = CreatePointTex(Cols, Rows, ownerPixels, linear: true, wrapURepeat: true);
            RegionTexture = CreatePointTex(Cols, Rows, regionPixels, linear: true, wrapURepeat: true);
            PaletteTexture = CreatePointTex(256, 1, palettePixels, linear: false, wrapURepeat: false);
        }

        private static Texture2D CreatePointTex(int w, int h, Color32[] pixels, bool linear, bool wrapURepeat)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, linear)
            {
                filterMode = FilterMode.Point,
                wrapModeU = wrapURepeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
                wrapModeV = TextureWrapMode.Clamp,
            };
            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            return tex;
        }

        public void SetRegionOwner(int regionId, byte newOwnerIdx)
        {
            if (Regions == null || regionId < 0 || regionId >= Regions.Length) return;
            HexRegionRuntime reg = Regions[regionId];
            if (reg == null || !reg.isLand || OwnerTexture == null) return;

            reg.ownerIdx = newOwnerIdx;
            for (int i = 0; i < reg.cellIds.Count; i++)
            {
                int cid = reg.cellIds[i];
                Cells[cid].ownerIdx = newOwnerIdx;
                ownerPixels[cid].r = newOwnerIdx;
            }
            OwnerTexture.SetPixels32(ownerPixels);
            OwnerTexture.Apply(false, false);
            if (TurkeyOwnerTexture != null && turkeyRegions != null)
            {
                for (int i = 0; i < turkeyRegions.Length; i++)
                    if (turkeyRegions[i] == regionId) turkeyOwnerPixels[i].r = newOwnerIdx;
                TurkeyOwnerTexture.SetPixels32(turkeyOwnerPixels);
                TurkeyOwnerTexture.Apply(false, false);
            }
        }

        public bool IsInsidePolarCap(float latDeg, float lonDeg)
        {
            return latDeg > LatTop || latDeg < LatBottom;
        }

        public void LatLonToUv(float latDeg, float lonDeg, out float u, out float v)
        {
            u = Mathf.Repeat((lonDeg - LonMin) / (LonMax - LonMin), 1f);
            v = Mathf.Clamp01((latDeg - LatBottom) / (LatTop - LatBottom));
        }

        public void UvToLatLon(float u, float v, out float latDeg, out float lonDeg)
        {
            lonDeg = LonMin + Mathf.Repeat(u, 1f) * (LonMax - LonMin);
            latDeg = LatBottom + Mathf.Clamp01(v) * (LatTop - LatBottom);
        }

        public int UvToRegionId(float u, float v)
        {
            if (Cells == null) return -1;
            if (turkeyRegions != null)
            {
                UvToCell(u, v, (int)TurkeyGrid.x, (int)TurkeyGrid.y, out int tx, out int ty);
                tx -= (int)TurkeyRect.x; ty -= (int)TurkeyRect.y;
                if (tx >= 0 && ty >= 0 && tx < (int)TurkeyRect.z && ty < (int)TurkeyRect.w)
                {
                    int index = ty * (int)TurkeyRect.z + tx;
                    if (turkeyOwnerPixels[index].a > 0) return turkeyRegions[index];
                }
            }
            UvToCell(u, v, Cols, Rows, out int col, out int row);
            return Cells[row * Cols + col].regionId;
        }

        private static void UvToCell(float u, float v, int cols, int rows, out int col, out int row)
        {
            const float sqrt3 = 1.7320508f;
            float wx = Mathf.Repeat(u, 1f) * (cols * sqrt3);
            float wy = Mathf.Clamp(v, 0f, 0.9999f) * (rows * 1.5f);

            float qf = (sqrt3 / 3f) * wx - (1f / 3f) * wy;
            float rf = (2f / 3f) * wy;
            float sf = -qf - rf;
            float rq = Mathf.Round(qf), rr = Mathf.Round(rf), rs = Mathf.Round(sf);
            float dq = Mathf.Abs(rq - qf), dr = Mathf.Abs(rr - rf), ds = Mathf.Abs(rs - sf);
            if (dq > dr && dq > ds) rq = -rr - rs;
            else if (dr > ds) rr = -rq - rs;

            row = Mathf.Clamp(Mathf.RoundToInt(rr), 0, rows - 1);
            col = ((Mathf.RoundToInt(rq) + (row / 2)) % cols + cols) % cols;
        }

        public int LatLonToRegionId(float latDeg, float lonDeg)
        {
            if (Cells == null || IsInsidePolarCap(latDeg, lonDeg)) return -1;
            LatLonToUv(latDeg, lonDeg, out float u, out float v);
            return UvToRegionId(u, v);
        }

        public void Dispose()
        {
            if (OwnerTexture != null) UnityEngine.Object.Destroy(OwnerTexture);
            if (RegionTexture != null) UnityEngine.Object.Destroy(RegionTexture);
            if (PaletteTexture != null) UnityEngine.Object.Destroy(PaletteTexture);
            if (TurkeyOwnerTexture != null) UnityEngine.Object.Destroy(TurkeyOwnerTexture);
            if (TurkeyRegionTexture != null) UnityEngine.Object.Destroy(TurkeyRegionTexture);
            OwnerTexture = RegionTexture = PaletteTexture = null;
            TurkeyOwnerTexture = TurkeyRegionTexture = null;
        }
    }
}
