#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

namespace AeternumGames.ShapeEditor
{
    // Keep the geometry independent of the optional RealtimeCSG assemblies.
    internal sealed class BrushTopology
    {
        internal struct Edge
        {
            internal short Face, Vertex;
            internal int Twin;
        }

        internal Vector3[] Vertices;
        internal Edge[] Edges;
        internal int[][] Faces;
        internal int[] SourceFaces;

        // Local brush units. Keep nearby vertices on opposite bin boundaries connected.
        private const float Weld = 0.00001f;

        internal static bool TryBuild(PolygonMesh mesh, out BrushTopology result)
        {
            result = null;
            if (mesh == null || mesh.Count < 4 || mesh.Count > short.MaxValue) return false;

            var points = new List<Vector3>();
            var bins = new Dictionary<(double, double, double), List<int>>();
            var faces = new List<List<int>>(mesh.Count);
            int edgeCount = 0;
            var sources = new List<int>(mesh.Count);
            for (int source = 0; source < mesh.Count; source++)
            {
                var polygon = mesh[source];
                if (polygon == null || polygon.Count < 3) return false;
                var ids = new List<int>(polygon.Count);
                foreach (var vertex in polygon)
                {
                    var p = vertex.position;
                    if (float.IsNaN(p.sqrMagnitude) || float.IsInfinity(p.sqrMagnitude)) return false;
                    int id = FindVertex(p, points, bins);
                    if (id > short.MaxValue) return false;
                    if (ids.Count == 0 || ids[ids.Count - 1] != id) ids.Add(id);
                }

                // A zero-scale cap collapses to an apex. Its side quads become triangles.
                if (ids.Count > 1 && ids[0] == ids[ids.Count - 1]) ids.RemoveAt(ids.Count - 1);
                if (ids.Count < 3) continue;
                if (new HashSet<int>(ids).Count != ids.Count) return false;
                sources.Add(source);
                faces.Add(ids);
                edgeCount += ids.Count;
            }
            if (faces.Count < 4 || edgeCount % 2 != 0 || points.Count - edgeCount / 2 + faces.Count != 2)
                return false;

            // For a convex solid the vertex average lies inside all outward planes.
            var center = Vector3.zero;
            foreach (var p in points) center += p;
            center /= points.Count;

            var edges = new Edge[edgeCount];
            var polygons = new int[faces.Count][];
            var normals = new Vector3[faces.Count];
            var directed = new Dictionary<(int, int), int>(edgeCount);
            int cursor = 0;
            for (int f = 0; f < faces.Count; f++)
            {
                var ids = faces[f];
                var origin = points[ids[0]];
                var normal = Vector3.zero;
                for (int j = 2; j < ids.Count; j++)
                    normal += Vector3.Cross(points[ids[j - 1]] - origin, points[ids[j]] - origin);
                float side = Vector3.Dot(normal, origin - center);
                if (side == 0 || float.IsNaN(side) || float.IsInfinity(side)) return false;
                if (side < 0) ids.Reverse();
                var outward = normal / (side < 0 ? -normal.magnitude : normal.magnitude);
                if (!(outward.sqrMagnitude > 0.99f)) return false;
                foreach (int id in ids)
                    if (Math.Abs(Vector3.Dot(outward, points[id] - origin)) > Weld) return false;
                normals[f] = outward;

                var indices = new int[ids.Count];
                int start = ids[ids.Count - 1];
                for (int j = 0; j < ids.Count; j++)
                {
                    int end = ids[j];
                    if (directed.ContainsKey((start, end))) return false;
                    directed.Add((start, end), cursor);
                    indices[j] = cursor;
                    // RealtimeCSG stores the destination vertex of a half-edge.
                    edges[cursor++] = new Edge { Face = (short)f, Vertex = (short)end };
                    start = end;
                }
                polygons[f] = indices;
            }

            foreach (var pair in directed)
            {
                if (!directed.TryGetValue((pair.Key.Item2, pair.Key.Item1), out int twin)) return false;
                edges[pair.Value].Twin = twin;
            }

            // Reject an inward fold before creating a scene object.
            foreach (var edge in edges)
            {
                var twin = edges[edge.Twin];
                var a = normals[edge.Face];
                var b = normals[twin.Face];
                var direction = points[edge.Vertex] - points[twin.Vertex];
                if (Vector3.Dot(Vector3.Cross(a, b), direction) < -Weld * direction.magnitude)
                    return false;
            }

            result = new BrushTopology
            {
                Vertices = points.ToArray(), Edges = edges,
                Faces = polygons, SourceFaces = sources.ToArray()
            };
            return true;
        }

        private static int FindVertex(Vector3 p, List<Vector3> points,
            Dictionary<(double, double, double), List<int>> bins)
        {
            double x = Math.Floor((double)p.x / Weld);
            double y = Math.Floor((double)p.y / Weld);
            double z = Math.Floor((double)p.z / Weld);
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!bins.TryGetValue((x + dx, y + dy, z + dz), out var near)) continue;
                foreach (int id in near)
                    if ((p - points[id]).sqrMagnitude <= Weld * Weld) return id;
            }

            if (!bins.TryGetValue((x, y, z), out var cell))
                bins.Add((x, y, z), cell = new List<int>(1));
            cell.Add(points.Count);
            points.Add(p);
            return points.Count - 1;
        }
    }
}
#endif
