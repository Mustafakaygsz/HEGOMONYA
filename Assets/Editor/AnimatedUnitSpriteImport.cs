using System;
using UnityEditor;
using UnityEngine;

// Scope import settings to this package; do not alter scenes, prefabs or other textures.
public sealed class AnimatedUnitSpriteImport : AssetPostprocessor
{
    const string Root = "Assets/Resources/Icons/Units/Animated/";
    const string ShipRoot = "Assets/Resources/Icons/Units/AnimatedShips/";
    const string TransportRoot = "Assets/Resources/Icons/Units/TransportShip/";

    void OnPreprocessTexture()
    {
        if ((!assetPath.StartsWith(Root, StringComparison.Ordinal) && !assetPath.StartsWith(ShipRoot, StringComparison.Ordinal)
            && !assetPath.StartsWith(TransportRoot, StringComparison.Ordinal)) || !assetPath.EndsWith(".png")) return;
        var importer = (TextureImporter)assetImporter;
        importer.textureType = TextureImporterType.Default;
        importer.textureShape = TextureImporterShape.Texture2D;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.maxTextureSize = 2048;
        importer.mipmapEnabled = false;
        importer.isReadable = false;
        importer.sRGBTexture = true;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.alphaIsTransparency = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Bilinear;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings {
            name = "Standalone", overridden = true, maxTextureSize = 2048,
            format = TextureImporterFormat.BC7, textureCompression = TextureImporterCompression.CompressedHQ
        });
    }

    public static void ValidateImport()
        => ValidateFolder(Root, "SOLDIER_ANIMATION_IMPORT_PASS");

    public static void ValidateShipImport()
        => ValidateFolder(ShipRoot, "SHIP_ANIMATION_IMPORT_PASS");

    public static void ValidateTransportImport()
        => ValidateFolder(TransportRoot, "TRANSPORT_SHIP_IMPORT_PASS");

    static void ValidateFolder(string root, string marker)
    {
        // Headless authoring validation only; no scene is opened or saved.
        int count = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { root.TrimEnd('/') }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (texture == null || importer == null) throw new InvalidOperationException("Missing soldier texture: " + path);
            importer.GetSourceTextureWidthAndHeight(out int width, out int height);
            if (texture.width != width || texture.height != height || width > 2048 || height > 2048 ||
                importer.mipmapEnabled || importer.isReadable || importer.npotScale != TextureImporterNPOTScale.None ||
                !importer.alphaIsTransparency || importer.textureShape != TextureImporterShape.Texture2D)
                throw new InvalidOperationException("Invalid unit texture import: " + path +
                    " source=" + width + "x" + height + ", actual=" + texture.width + "x" + texture.height +
                    ", mipmap=" + importer.mipmapEnabled + ", readable=" + importer.isReadable + ", npot=" + importer.npotScale);
            count++;
        }
        if (count == 0) throw new InvalidOperationException("No soldier texture pages found.");
        Debug.Log(marker + ": " + count + " pages, original sizes, alpha, no mipmaps/readability.");
    }
}
