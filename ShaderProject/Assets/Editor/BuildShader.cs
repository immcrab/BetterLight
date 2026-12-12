// BetterLight shader bundle builder. Based on Dio's original GorillaLighting mod; full credit to Dio.
using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildShader
{
    public static void Run()
    {
        const string path = "Assets/BetterLight.shader";
        Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
        if (!shader || ShaderUtil.ShaderHasError(shader))
            throw new Exception("BetterLight shader could not be imported.");
        string output = Path.GetFullPath("../dist");
        Directory.CreateDirectory(output);
        var asset = new AssetBundleBuild { assetBundleName = "betterlight.fx", assetNames = new[] { path } };
        var manifest = BuildPipeline.BuildAssetBundles(output, new[] { asset },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode,
            BuildTarget.StandaloneWindows64);
        if (!manifest || ShaderUtil.ShaderHasError(shader))
            throw new Exception("Shader bundle compilation failed.");
        VerifyBundle(Path.Combine(output, asset.assetBundleName));
    }

    private static void VerifyBundle(string path)
    {
        var bundle = AssetBundle.LoadFromFile(path);
        var shader = bundle.LoadAsset<Shader>("Assets/BetterLight.shader");
        var material = new Material(shader);
        var target = RenderTexture.GetTemporary(16, 16, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var source = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
        var readback = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
        var previous = RenderTexture.active;
        try
        {
            if (!shader.isSupported || material.FindPass("StereoInstanced") != 1)
                throw new Exception("Missing graphics passes in bundle.");
            source.SetPixel(0, 0, new Color(0.125f, 0.25f, 0.375f, 1));
            source.Apply();
            material.SetTexture("_BlitTexture", source);
            material.SetVector("_BlitScaleBias", new Vector4(1, 1, 0, 0));
            material.SetFloat("_Saturation", 1);
            material.SetFloat("_ExposureScale", 2);
            using (var cmd = new CommandBuffer())
            {
                cmd.SetRenderTarget(target);
                cmd.ClearRenderTarget(false, true, Color.black);
                cmd.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3);
                Graphics.ExecuteCommandBuffer(cmd);
            }
            RenderTexture.active = target;
            readback.ReadPixels(new Rect(8, 8, 1, 1), 0, 0);
            var pixel = readback.GetPixel(0, 0);
            if (Mathf.Abs(pixel.r - 0.25f) + Mathf.Abs(pixel.g - 0.5f) + Mathf.Abs(pixel.b - 0.75f) > 0.04f)
                throw new Exception("Unexpected exposure test pixel " + pixel);
            Debug.Log("BetterLight GPU exposure test passed: " + pixel);
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            UnityEngine.Object.DestroyImmediate(source);
            UnityEngine.Object.DestroyImmediate(readback);
            UnityEngine.Object.DestroyImmediate(material);
            bundle.Unload(true);
        }
    }
}
