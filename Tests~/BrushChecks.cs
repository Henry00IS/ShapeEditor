#if UNITY_EDITOR
// Copy to Assets/Editor in a disposable project with RealtimeCSG installed.
using System;
using AeternumGames.ShapeEditor;
using RealtimeCSG.Components;
using RealtimeCSG.Foundation;
using UnityEditor;
using UnityEngine;

public static class BrushChecks
{
    [MenuItem("Tools/Shape Editor/Check RealtimeCSG brushes")]
    public static void Run()
    {
        if (!ExternalRealtimeCSG.IsAvailable()) throw new Exception("RealtimeCSG not available");
        var root = new GameObject("Temporary brush checks");
        var materials = new Material[6];
        try
        {
            for (int i = 0; i < materials.Length; i++)
                materials[i] = new Material(Shader.Find("Standard"));
            var square = new PolygonMesh { new Polygon {
                new Vertex(-1,-1), new Vertex(1,-1), new Vertex(1,1), new Vertex(-1,1)
            }};
            var parent = root.transform;
            var cube = MeshGenerator.CreateExtrudedPolygonMeshes(square, 1f)[0];
            Check(parent, "Cube", cube, materials, 8, 24, 6);
            cube[0].Reverse();
            cube.booleanOperator = PolygonBooleanOperator.Difference;
            Check(parent, "Subtraction", cube, materials, 8, 24, 6);

            foreach (float scale in new[] { 0.5f, 0f })
            foreach (bool front in new[] { false, true })
            {
                var small = new Vector2(scale, scale);
                var meshes = MeshGenerator.CreateScaleExtrudedMeshes(square, 1f,
                    front ? small : Vector2.one, front ? Vector2.one : small, new Vector2(0.125f, -0.25f));
                bool apex = scale == 0f;
                Check(parent, $"Front={front} scale={scale}", meshes[0], materials,
                    apex ? 5 : 8, apex ? 16 : 24, apex ? 5 : 6);
            }

            int before = parent.childCount;
            cube.RemoveAt(0);
            if (ExternalRealtimeCSG.CreateBrushFromPolygonMesh(parent, "Open", cube) != null ||
                parent.childCount != before) throw new Exception("Open brush added to scene");
            Debug.Log("PASS ShapeEditor RealtimeCSG brushes");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
            foreach (var material in materials)
                if (material != null) UnityEngine.Object.DestroyImmediate(material);
        }
    }

    private static void Check(Transform parent, string name, PolygonMesh input, Material[] materials,
        int vertices, int edges, int faces)
    {
        var brush = ExternalRealtimeCSG.CreateBrushFromPolygonMesh(parent, name, input, materials) as CSGBrush;
        if (brush == null || brush.transform.parent != parent) throw new Exception(name + " parent");
        var mesh = brush.ControlMesh;
        if (!mesh.Valid || mesh.Vertices.Length != vertices || mesh.Edges.Length != edges ||
            mesh.Polygons.Length != faces || brush.Shape.Surfaces.Length != faces)
            throw new Exception(name + " topology");
        if ((brush.OperationType == CSGOperationType.Subtractive) !=
            (input.booleanOperator == PolygonBooleanOperator.Difference))
            throw new Exception(name + " operation");
        for (int i = 0; i < edges; i++)
        {
            var edge = mesh.Edges[i];
            if (edge.TwinIndex == i || mesh.Edges[edge.TwinIndex].TwinIndex != i)
                throw new Exception(name + " twin " + i);
        }
        for (int i = 0; i < faces; i++)
        {
            var surface = brush.Shape.Surfaces[i];
            if (surface.TexGenIndex != i || brush.Shape.TexGens[i].RenderMaterial != materials[i] ||
                !(surface.Plane.normal.sqrMagnitude > 0.99f)) throw new Exception(name + " surface " + i);
        }
        Debug.Log($"PASS {name}: {vertices} vertices, {edges} half-edges, {faces} faces");
    }
}
#endif
