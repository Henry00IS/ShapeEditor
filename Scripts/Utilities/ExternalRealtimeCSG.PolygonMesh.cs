#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEngine;

namespace AeternumGames.ShapeEditor
{
    public partial class ExternalRealtimeCSG
    {
        private static MeshApi meshApi;

        public static MonoBehaviour CreateBrushFromPolygonMesh(Transform parent, string brushName, PolygonMesh mesh)
        {
            return CreateBrushFromPolygonMesh(parent, brushName, mesh, null);
        }

        // One material per original face, including any cap that collapses to an apex.
        public static MonoBehaviour CreateBrushFromPolygonMesh(Transform parent, string brushName,
            PolygonMesh mesh, Material[] materials)
        {
            if (!IsAvailable()) return null;
            if (!BrushTopology.TryBuild(mesh, out var topology))
            {
                Debug.LogWarning("Shape Editor: expected a closed convex brush. Check the caps and side faces.");
                return null;
            }

            if (meshApi == null) meshApi = new MeshApi();
            if (!meshApi.Supported)
            {
                // Older plug-ins may expose the plane factory only.
                var planes = mesh.ToMaterialPlanes();
                var legacy = CreateBrushFromPlanes(brushName, planes.planes, materials, mesh.booleanOperator);
                if (legacy != null) legacy.transform.SetParent(parent, false);
                return legacy;
            }

            if (!meshApi.TryConvert(topology, materials, out var control, out var shape))
            {
                Debug.LogWarning("Shape Editor: RealtimeCSG rejected the control mesh.");
                return null;
            }

            var brush = (MonoBehaviour)createBrushMethod.Invoke(null, new object[] { parent, brushName, control, shape });
            if (brush != null && mesh.booleanOperator == PolygonBooleanOperator.Difference)
                csgBrushOperationType.SetValue(brush, csgOperationTypeSubtractive);
            return brush;
        }

        // Resolve the optional API once, outside the face and edge loops.
        private sealed class MeshApi
        {
            private readonly ConstructorInfo newControl, newShape, newPolygon, newEdge, newTexGen;
            private readonly FieldInfo vertices, edges, polygons, surfaces, texGens, flags;
            private readonly FieldInfo plane, tangent, binormal, texGenIndex, defaultMaterial, defaultFlags;
            private readonly PropertyInfo valid, normal;
            private readonly MethodInfo polygonPlane, tangents, validate;
            internal readonly bool Supported;

            internal MeshApi()
            {
                var args = createBrushMethod.GetParameters();
                var control = args[2].ParameterType;
                var shape = args[3].ParameterType;
                vertices = control.GetField("Vertices");
                edges = control.GetField("Edges");
                polygons = control.GetField("Polygons");
                valid = control.GetProperty("Valid");
                surfaces = shape.GetField("Surfaces");
                texGens = shape.GetField("TexGens");
                flags = shape.GetField("TexGenFlags");

                var surface = surfaces?.FieldType.GetElementType();
                plane = surface?.GetField("Plane");
                tangent = surface?.GetField("Tangent");
                binormal = surface?.GetField("BiNormal");
                texGenIndex = surface?.GetField("TexGenIndex");
                normal = plane?.FieldType.GetProperty("normal");

                newControl = control.GetConstructor(Type.EmptyTypes);
                newShape = shape.GetConstructor(new[] { typeof(int) });
                newPolygon = polygons?.FieldType.GetElementType()?.GetConstructor(new[] { typeof(int[]), typeof(int) });
                newEdge = edges?.FieldType.GetElementType()?.GetConstructor(
                    new[] { typeof(short), typeof(int), typeof(short), typeof(bool) });
                // Unity 6 renamed the material type. Use the type this plug-in was built with.
                var texGen = texGens?.FieldType.GetElementType();
                var physicsMaterial = texGen?.GetField("PhysicsMaterial")?.FieldType;
                if (physicsMaterial != null)
                    newTexGen = texGen.GetConstructor(new[] { typeof(Material), physicsMaterial });

                var settings = ExternalRealtimeCSG.GetType("RealtimeCSG.CSGSettings");
                defaultMaterial = settings?.GetField("DefaultMaterial");
                defaultFlags = settings?.GetField("DefaultTexGenFlags");
                var geometry = ExternalRealtimeCSG.GetType("RealtimeCSG.GeometryUtility");
                polygonPlane = geometry?.GetMethod("CalcPolygonPlane", new[] { control, typeof(short) });
                var output = typeof(Vector3).MakeByRefType();
                tangents = geometry?.GetMethod("CalculateTangents", new[] { typeof(Vector3), output, output });
                validate = ExternalRealtimeCSG.GetType("RealtimeCSG.ControlMeshUtility")?.GetMethod("Validate", new[] { control, shape });

                Supported = vertices != null && valid?.CanWrite == true && flags != null &&
                    tangent != null && binormal != null && texGenIndex != null && normal != null &&
                    newControl != null && newShape != null && newPolygon != null && newEdge != null &&
                    newTexGen != null && defaultMaterial != null && defaultFlags != null &&
                    polygonPlane != null && tangents != null && validate != null;
            }

            internal bool TryConvert(BrushTopology mesh, Material[] materials, out object control, out object shape)
            {
                int count = mesh.Faces.Length;
                control = newControl.Invoke(null);
                var links = Array.CreateInstance(newEdge.DeclaringType, mesh.Edges.Length);
                var faces = Array.CreateInstance(newPolygon.DeclaringType, count);
                for (int i = 0; i < mesh.Edges.Length; i++)
                {
                    var e = mesh.Edges[i];
                    links.SetValue(newEdge.Invoke(new object[] { e.Face, e.Twin, e.Vertex, true }), i);
                }
                for (int i = 0; i < count; i++)
                    faces.SetValue(newPolygon.Invoke(new object[] { mesh.Faces[i], i }), i);
                vertices.SetValue(control, mesh.Vertices);
                edges.SetValue(control, links);
                polygons.SetValue(control, faces);

                shape = newShape.Invoke(new object[] { count });
                var data = (Array)surfaces.GetValue(shape);
                var textures = (Array)texGens.GetValue(shape);
                var options = (Array)flags.GetValue(shape);
                var fallback = (Material)defaultMaterial.GetValue(null);
                var defaults = defaultFlags.GetValue(null);
                for (int i = 0; i < count; i++)
                {
                    var facePlane = polygonPlane.Invoke(null, new object[] { control, (short)i });
                    var n = (Vector3)normal.GetValue(facePlane);
                    if (!(n.sqrMagnitude > 0.99f && n.sqrMagnitude < 1.01f)) return false;
                    var axes = new object[] { n, null, null };
                    tangents.Invoke(null, axes);
                    // Surface is a value type. Write the edited copy back to its array.
                    var surface = data.GetValue(i);
                    plane.SetValue(surface, facePlane);
                    tangent.SetValue(surface, axes[1]);
                    binormal.SetValue(surface, axes[2]);
                    texGenIndex.SetValue(surface, i);
                    data.SetValue(surface, i);

                    int source = mesh.SourceFaces[i];
                    var material = materials != null && source < materials.Length ? materials[source] : null;
                    textures.SetValue(newTexGen.Invoke(new object[] { material != null ? material : fallback, null }), i);
                    options.SetValue(defaults, i);
                }
                if (!(bool)validate.Invoke(null, new[] { control, shape })) return false;
                valid.SetValue(control, true);
                return true;
            }
        }
    }
}
#endif
