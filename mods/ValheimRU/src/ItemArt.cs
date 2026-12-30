using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using Jotunn.Managers;
using UnityEngine;

namespace ValheimRU;

internal static class ItemArt
{
    private static readonly Assembly Assembly = typeof(ItemArt).Assembly;
    private static readonly Dictionary<string, Part[]> Models = new();
    private static readonly Dictionary<string, Sprite> Icons = new();
    private static readonly Dictionary<string, Material> Skins = new();
    private static Shader surfaceShader;

    private sealed class Part
    {
        internal Mesh Mesh;
        internal Material Material;
    }

    internal static Sprite Icon(string name)
    {
        if (Icons.TryGetValue(name, out var icon)) return icon;
        using var resource = Open(name, "png");
        using var data = new MemoryStream();
        resource.CopyTo(data);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = name };
        if (!ImageConversion.LoadImage(texture, data.ToArray(), true))
            throw new InvalidDataException($"Не удалось загрузить иконку {name}.");
        texture.wrapMode = TextureWrapMode.Clamp;
        icon = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), Vector2.one * .5f);
        icon.name = name;
        Icons.Add(name, icon);
        return icon;
    }

    internal static bool HasAlbedo(string name) =>
        Assembly.GetManifestResourceInfo($"Art.{name}.albedo") != null;

    internal static GameObject Add(GameObject parent, string name, string skin = null)
    {
        var model = new GameObject(name) { layer = parent.layer };
        model.transform.SetParent(parent.transform, false);
        if (!Models.TryGetValue(name, out var parts))
        {
            parts = Read(name);
            Models.Add(name, parts);
        }
        foreach (var part in parts)
        {
            var surface = new GameObject("Поверхность") { layer = parent.layer };
            surface.transform.SetParent(model.transform, false);
            surface.AddComponent<MeshFilter>().sharedMesh = part.Mesh;
            surface.AddComponent<MeshRenderer>().sharedMaterial = skin == null ? part.Material : GetSkin(skin, part.Material);
        }
        return model;
    }

    internal static void ReplaceItem(GameObject prefab, string name)
    {
        HideSource(prefab);
        foreach (var collider in prefab.GetComponentsInChildren<Collider>(true))
            collider.enabled = false;
        var model = Add(prefab, name);
        var bounds = model.GetComponentInChildren<MeshFilter>().sharedMesh.bounds;
        foreach (var filter in model.GetComponentsInChildren<MeshFilter>())
            bounds.Encapsulate(filter.sharedMesh.bounds);
        var box = prefab.AddComponent<BoxCollider>();
        box.center = bounds.center;
        box.size = Vector3.Max(bounds.size, Vector3.one * .08f);
        prefab.GetComponent<ItemDrop>().m_itemData.m_shared.m_icons = new[] { Icon(name) };
    }

    internal static void HideSource(GameObject prefab)
    {
        foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true))
            renderer.enabled = false;
    }

    private static Stream Open(string name, string extension) =>
        Assembly.GetManifestResourceStream($"Art.{name}.{extension}") ??
        throw new FileNotFoundException($"Не найден ресурс {name}.{extension}.");

    private static Material GetSkin(string name, Material template)
    {
        if (Skins.TryGetValue(name, out var material)) return material;
        material = new Material(template) { name = name, mainTexture = ReadAlbedo(name) };
        Skins.Add(name, material);
        return material;
    }

    private static Texture2D ReadAlbedo(string name)
    {
        using var source = Open(name, "albedo");
        using var data = new MemoryStream();
        source.CopyTo(data);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = name };
        if (!ImageConversion.LoadImage(texture, data.ToArray(), true))
            throw new InvalidDataException($"Не удалось загрузить текстуру {name}.");
        return texture;
    }

    private static Part[] Read(string name)
    {
        using var texturedMesh = Assembly.GetManifestResourceStream($"Art.{name}.uvmesh");
        using var legacyMesh = texturedMesh == null ? Open(name, "mesh") : null;
        using var resource = new GZipStream(texturedMesh ?? legacyMesh, CompressionMode.Decompress);
        using var reader = new BinaryReader(resource);
        Texture2D albedo = texturedMesh == null ? Texture2D.whiteTexture : ReadAlbedo(name);
        if (!surfaceShader)
        {
            var template = PrefabManager.Instance.GetPrefab("Wood");
            surfaceShader = template.GetComponentInChildren<MeshRenderer>(true).sharedMaterial.shader;
        }
        var parts = new Part[reader.ReadInt32()];
        for (int part = 0; part < parts.Length; ++part)
        {
            var color = new Color(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var material = new Material(surfaceShader) { color = color, name = name };
            float metal = reader.ReadSingle();
            float smoothness = reader.ReadSingle();
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", metal);
            if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", smoothness);
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", albedo);
            var vertices = new Vector3[reader.ReadInt32()];
            var normals = new Vector3[vertices.Length];
            var texCoords = new Vector2[vertices.Length];
            var triangles = new int[vertices.Length];
            for (int i = 0; i < vertices.Length; ++i)
            {
                vertices[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                normals[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                texCoords[i] = texturedMesh != null
                    ? new Vector2(reader.ReadSingle(), reader.ReadSingle())
                    : new Vector2(vertices[i].x + vertices[i].z, vertices[i].y + vertices[i].z);
                triangles[i] = i;
            }
            var mesh = new Mesh { name = name, vertices = vertices, normals = normals, triangles = triangles, uv = texCoords };
            mesh.RecalculateTangents();
            mesh.UploadMeshData(true);
            parts[part] = new Part { Mesh = mesh, Material = material };
        }
        return parts;
    }
}
