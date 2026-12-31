#if UNITY_EDITOR
// Copy to Assets/Editor. Choose the folder extracted from S2D.Projects.Bad.zip (#17).
using System;
using System.IO;
using AeternumGames.ShapeEditor;
using UnityEditor;
using UnityEngine;

public static class ContactChecks
{
    [MenuItem("Tools/Shape Editor/Check four contact projects")]
    public static void Run()
    {
        var dir = Environment.GetEnvironmentVariable("SHAPE_SAMPLES");
        if (string.IsNullOrEmpty(dir))
        {
            if (Application.isBatchMode) throw new Exception("Set SHAPE_SAMPLES to the extracted samples folder.");
            dir = EditorUtility.OpenFolderPanel("Folder containing the four .s2d files", "", "");
            if (string.IsNullOrEmpty(dir)) return;
        }

        Check(dir, "Crash.s2d", 0.5);
        Check(dir, "Crash2.s2d", 1.53625);
        Check(dir, "ExtrudeFail.s2d", 0.79375);
        Check(dir, "PolygonFail.s2d", 1.96875);
        Debug.Log("PASS ShapeEditor contact projects");
    }

    private static void Check(string dir, string name, double expected)
    {
        var json = File.ReadAllText(Path.Combine(dir, name));
        foreach (bool useHoles in new[] { false, true })
        {
            var project = JsonUtility.FromJson<AeternumGames.ShapeEditor.Project>(json);
            project.Validate();
            var parts = project.GenerateConvexPolygons(useHoles);
            if (name == "Crash.s2d" && parts.Count != 4)
                throw new Exception("Crash.s2d must keep four separate triangles.");

            double area = 0;
            foreach (var p in parts)
            {
                double size = p.GetSignedArea2D();
                if (p.Count < 3 || !(size > 0)) throw new Exception(name + " invalid polygon");
                for (int i = 0; i < p.Count; i++)
                {
                    var a = p[i].position;
                    var b = p[(i + 1) % p.Count].position;
                    foreach (var v in p)
                        if (Vector3.Cross(b - a, v.position - a).z < -0.00001f)
                            throw new Exception(name + " non-convex result");
                }
                area += p.booleanOperator == PolygonBooleanOperator.Difference ? -size : size;
            }

            // At unit depth the signed volume must equal the original filled area.
            var meshes = MeshGenerator.CreateExtrudedPolygonMeshes(parts, 1f);
            double volume = 0;
            foreach (var mesh in meshes)
            {
                double piece = 0;
                foreach (var face in mesh)
                {
                    var a = face[0].position;
                    for (int i = 2; i < face.Count; ++i)
                        piece += Vector3.Dot(a, Vector3.Cross(face[i - 1].position, face[i].position)) / 6.0;
                }
                if (!(Math.Abs(piece) > 0)) throw new Exception(name + " empty extrusion");
                volume += mesh.booleanOperator == PolygonBooleanOperator.Difference ? -Math.Abs(piece) : Math.Abs(piece);
            }
            if (meshes.Count != parts.Count || !(Math.Abs(area - expected) < 0.00001) ||
                !(Math.Abs(volume - expected) < 0.00001))
                throw new Exception($"{name}: area {area}, volume {volume}, expected {expected}");
            Debug.Log($"PASS {name}: useHoles={useHoles}, {meshes.Count} solids, area={area}, volume={volume}");
        }
    }
}
#endif
