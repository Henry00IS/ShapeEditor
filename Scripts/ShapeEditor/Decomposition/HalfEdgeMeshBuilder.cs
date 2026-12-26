#if UNITY_EDITOR

using System.Collections.Generic;
using UnityEngine;

namespace AeternumGames.ShapeEditor
{
    /// <summary>
    /// A plain half-edge representation of a polygon mesh using simple arrays. Edge <c>e</c> runs
    /// from vertex <c>edgeVertex[e]</c> to the origin vertex of the next edge in its polygon.
    /// </summary>
    public class HalfEdgeMesh
    {
        /// <summary>The welded vertex positions.</summary>
        public Vector3[] vertices;

        /// <summary>For each edge the opposite edge (B -> A for A -> B). Always valid.</summary>
        public int[] edgeTwin;

        /// <summary>For each edge the index of the polygon that it belongs to.</summary>
        public int[] edgePolygon;

        /// <summary>For each edge the index of its origin vertex.</summary>
        public int[] edgeVertex;

        /// <summary>For each polygon the edge indices in winding order.</summary>
        public int[][] polygonEdges;

        /// <summary>For each polygon the index of the polygon in the source mesh.</summary>
        public int[] polygonSource;

        /// <summary>Gets the index of the vertex that the edge points to.</summary>
        public int GetEdgeEnd(int edge)
        {
            var edges = polygonEdges[edgePolygon[edge]];
            for (int i = 0; i < edges.Length; i++)
                if (edges[i] == edge)
                    return edgeVertex[edges[(i + 1) % edges.Length]];
            return -1;
        }
    }

    /// <summary>
    /// Converts a <see cref="PolygonMesh"/> into a <see cref="HalfEdgeMesh"/> with faces wound
    /// counter-clockwise seen from outside (RealtimeCSG convention). This class has no dependencies on any CSG
    /// library.
    /// </summary>
    public static class HalfEdgeMeshBuilder
    {
        /// <summary>Attempts to build a half-edge mesh.</summary>
        /// <param name="mesh">The polygon mesh to convert.</param>
        /// <param name="epsilon">The distance within which vertices are welded and below which faces are degenerate.</param>
        /// <param name="result">The half-edge mesh on success.</param>
        /// <param name="error">The reason for failure.</param>
        public static bool TryBuild(PolygonMesh mesh, float epsilon, out HalfEdgeMesh result, out string error)
        {
            result = null;
            error = null;

            if (mesh == null || mesh.Count == 0)
            {
                error = "The polygon mesh is empty.";
                return false;
            }
            if (!(epsilon > 0f))
            {
                error = "The epsilon must be greater than zero.";
                return false;
            }

            // weld the vertices using a spatial hash with cells of epsilon size.
            var vertices = new List<Vector3>();
            var cells = new Dictionary<Vector3Int, List<int>>();

            // the cleaned faces as indices into the welded vertices.
            var faces = new List<List<int>>();
            var faceSources = new List<int>();
            var scratch = new List<int>();

            int polygonCount = mesh.Count;
            for (int p = 0; p < polygonCount; p++)
            {
                var polygon = mesh[p];
                scratch.Clear();

                int vertexCount = polygon.Count;
                for (int i = 0; i < vertexCount; i++)
                {
                    int index = Weld(polygon[i].position, epsilon, vertices, cells);

                    // remove consecutive duplicates.
                    if (scratch.Count > 0 && scratch[scratch.Count - 1] == index)
                        continue;
                    scratch.Add(index);
                }
                // the face is a loop so the last may duplicate the first.
                while (scratch.Count > 1 && scratch[scratch.Count - 1] == scratch[0])
                    scratch.RemoveAt(scratch.Count - 1);

                if (scratch.Count < 3)
                    continue;

                if (NewellNormalLength(scratch, vertices) < epsilon)
                    continue;

                faces.Add(new List<int>(scratch));
                faceSources.Add(p);
            }

            if (faces.Count == 0)
            {
                error = "No valid faces remain after removing degenerate faces.";
                return false;
            }

            // drop the vertices that only belonged to discarded faces.
            var remap = new int[vertices.Count];
            for (int i = 0; i < remap.Length; i++)
                remap[i] = -1;
            var used = new List<Vector3>(vertices.Count);
            for (int f = 0; f < faces.Count; f++)
            {
                var face = faces[f];
                for (int i = 0; i < face.Count; i++)
                {
                    int old = face[i];
                    if (remap[old] < 0)
                    {
                        remap[old] = used.Count;
                        used.Add(vertices[old]);
                    }
                    face[i] = remap[old];
                }
            }
            vertices = used;

            // a vertex of one face may lie on an edge of another face (a t-junction), e.g. when a
            // side face collapses onto a line. the edge is split there so that the twins pair up.
            SplitTJunctions(faces, vertices, epsilon);

            // RealtimeCSG winds faces counter-clockwise seen from outside (the right-hand normal
            // points outwards, as in Newell's method). a closed mesh wound that way has a positive
            // signed volume, so a negative volume means the input is inside out.
            if (SignedVolume(faces, vertices) < 0f)
            {
                for (int f = 0; f < faces.Count; f++)
                    faces[f].Reverse();
            }

            // build the half-edges and register the directed edges.
            int totalEdges = 0;
            for (int f = 0; f < faces.Count; f++)
                totalEdges += faces[f].Count;

            var edgeTwin = new int[totalEdges];
            var edgePolygon = new int[totalEdges];
            var edgeVertex = new int[totalEdges];
            var polygonEdges = new int[faces.Count][];
            var directed = new Dictionary<long, int>(totalEdges);

            int edge = 0;
            for (int f = 0; f < faces.Count; f++)
            {
                var face = faces[f];
                int n = face.Count;
                var edges = new int[n];
                for (int i = 0; i < n; i++)
                {
                    int a = face[i];
                    int b = face[(i + 1) % n];

                    long key = EdgeKey(a, b);
                    if (directed.ContainsKey(key))
                    {
                        error = "Non-manifold or inconsistently wound mesh: directed edge " + a + " -> " + b + " is used by more than one face (face " + faceSources[f] + ").";
                        return false;
                    }

                    directed.Add(key, edge);
                    edgeVertex[edge] = a;
                    edgePolygon[edge] = f;
                    edgeTwin[edge] = -1;
                    edges[i] = edge;
                    edge++;
                }
                polygonEdges[f] = edges;
            }

            // pair the twins.
            for (int f = 0; f < faces.Count; f++)
            {
                var face = faces[f];
                int n = face.Count;
                var edges = polygonEdges[f];
                for (int i = 0; i < n; i++)
                {
                    int a = face[i];
                    int b = face[(i + 1) % n];
                    if (!directed.TryGetValue(EdgeKey(b, a), out int twin))
                    {
                        error = "Open mesh: edge " + a + " -> " + b + " of face " + faceSources[f] + " has no twin (missing twin edge " + b + " -> " + a + ").";
                        return false;
                    }
                    edgeTwin[edges[i]] = twin;
                }
            }

            result = new HalfEdgeMesh
            {
                vertices = vertices.ToArray(),
                edgeTwin = edgeTwin,
                edgePolygon = edgePolygon,
                edgeVertex = edgeVertex,
                polygonEdges = polygonEdges,
                polygonSource = faceSources.ToArray(),
            };
            return true;
        }

        /// <summary>
        /// Gets whether the mesh encloses any volume. Closed meshes without volume can occur, e.g. a
        /// zero-thickness sliver of two back-to-back faces; they are valid half-edge meshes but not solids.
        /// </summary>
        /// <param name="mesh">The half-edge mesh to inspect.</param>
        /// <param name="minimumVolume">The volume below which the mesh is considered flat.</param>
        public static bool HasVolume(HalfEdgeMesh mesh, float minimumVolume = 1e-6f)
        {
            double volume = 0.0;
            for (int p = 0; p < mesh.polygonEdges.Length; p++)
            {
                var edges = mesh.polygonEdges[p];
                var v0 = mesh.vertices[mesh.edgeVertex[edges[0]]];
                for (int i = 1; i < edges.Length - 1; i++)
                    volume += Vector3.Dot(v0, Vector3.Cross(mesh.vertices[mesh.edgeVertex[edges[i]]], mesh.vertices[mesh.edgeVertex[edges[i + 1]]]));
            }
            return Mathf.Abs((float)(volume / 6.0)) > minimumVolume;
        }

        /// <summary>
        /// Describes why a half-edge mesh is not a closed convex solid (for diagnostics): the worst
        /// face that is not planar and the worst vertex in front of a face plane.
        /// </summary>
        /// <param name="mesh">The half-edge mesh to inspect.</param>
        /// <returns>A short description of the worst violations.</returns>
        public static string DescribeConvexity(HalfEdgeMesh mesh)
        {
            float worstPlanarity = 0f, worstConvexity = 0f;
            int planarityFace = -1, convexityFace = -1;

            for (int p = 0; p < mesh.polygonEdges.Length; p++)
            {
                var edges = mesh.polygonEdges[p];
                int n = edges.Length;

                // the Newell normal and the centroid of the face.
                Vector3 normal = Vector3.zero, centroid = Vector3.zero;
                for (int i = 0; i < n; i++)
                {
                    var c = mesh.vertices[mesh.edgeVertex[edges[i]]];
                    var d = mesh.vertices[mesh.edgeVertex[edges[(i + 1) % n]]];
                    normal.x += (c.y - d.y) * (c.z + d.z);
                    normal.y += (c.z - d.z) * (c.x + d.x);
                    normal.z += (c.x - d.x) * (c.y + d.y);
                    centroid += c;
                }
                centroid /= n;
                normal.Normalize();

                // vertices of the face itself must lie on its plane.
                for (int i = 0; i < n; i++)
                {
                    float distance = Mathf.Abs(Vector3.Dot(mesh.vertices[mesh.edgeVertex[edges[i]]] - centroid, normal));
                    if (distance > worstPlanarity) { worstPlanarity = distance; planarityFace = p; }
                }

                // all vertices of the mesh must lie behind the plane of the face.
                for (int v = 0; v < mesh.vertices.Length; v++)
                {
                    float distance = Vector3.Dot(mesh.vertices[v] - centroid, normal);
                    if (distance > worstConvexity) { worstConvexity = distance; convexityFace = p; }
                }
            }

            return "polygons: " + mesh.polygonEdges.Length + ", vertices: " + mesh.vertices.Length +
                ", worst non-planar face: " + planarityFace + " (" + worstPlanarity.ToString("0.#####") + ")" +
                ", worst concave face: " + convexityFace + " (" + worstConvexity.ToString("0.#####") + ")";
        }

        /// <summary>Inserts every vertex that lies inside an edge of a face into that face.</summary>
        private static void SplitTJunctions(List<List<int>> faces, List<Vector3> vertices, float epsilon)
        {
            float epsilonSqr = epsilon * epsilon;
            var found = new List<int>();
            var foundT = new List<float>();

            for (int f = 0; f < faces.Count; f++)
            {
                var face = faces[f];
                int n = face.Count;
                var result = new List<int>(n + 2);

                for (int i = 0; i < n; i++)
                {
                    int a = face[i];
                    int b = face[(i + 1) % n];
                    result.Add(a);

                    var pa = vertices[a];
                    var ab = vertices[b] - pa;
                    float lengthSqr = ab.x * ab.x + ab.y * ab.y + ab.z * ab.z;
                    if (lengthSqr <= epsilonSqr) continue;

                    found.Clear();
                    foundT.Clear();
                    for (int v = 0; v < vertices.Count; v++)
                    {
                        if (v == a || v == b || face.Contains(v)) continue;

                        var d = vertices[v] - pa;
                        float t = (d.x * ab.x + d.y * ab.y + d.z * ab.z) / lengthSqr;
                        if (t <= 0f || t >= 1f) continue;

                        var off = d - ab * t;
                        if (off.x * off.x + off.y * off.y + off.z * off.z > epsilonSqr) continue;

                        // insertion sort by the position along the edge.
                        int at = found.Count;
                        while (at > 0 && foundT[at - 1] > t) at--;
                        found.Insert(at, v);
                        foundT.Insert(at, t);
                    }

                    for (int k = 0; k < found.Count; k++)
                        result.Add(found[k]);
                }

                faces[f] = result;
            }
        }

        private static long EdgeKey(int a, int b)
        {
            return ((long)a << 32) | (uint)b;
        }

        /// <summary>The signed volume enclosed by the faces, positive when they are counter-clockwise seen from outside.</summary>
        private static float SignedVolume(List<List<int>> faces, List<Vector3> vertices)
        {
            double volume = 0.0;
            for (int f = 0; f < faces.Count; f++)
            {
                var face = faces[f];
                var v0 = vertices[face[0]];
                for (int i = 1; i < face.Count - 1; i++)
                    volume += Vector3.Dot(v0, Vector3.Cross(vertices[face[i]], vertices[face[i + 1]]));
            }
            return (float)(volume / 6.0);
        }

        private static int Weld(Vector3 position, float epsilon, List<Vector3> vertices, Dictionary<Vector3Int, List<int>> cells)
        {
            float inv = 1f / epsilon;
            var cell = new Vector3Int(
                Mathf.FloorToInt(position.x * inv),
                Mathf.FloorToInt(position.y * inv),
                Mathf.FloorToInt(position.z * inv));

            float epsilonSqr = epsilon * epsilon;
            for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            for (int z = -1; z <= 1; z++)
            {
                if (!cells.TryGetValue(new Vector3Int(cell.x + x, cell.y + y, cell.z + z), out var list))
                    continue;
                for (int i = 0; i < list.Count; i++)
                {
                    var d = vertices[list[i]] - position;
                    if (d.x * d.x + d.y * d.y + d.z * d.z <= epsilonSqr)
                        return list[i];
                }
            }

            int index = vertices.Count;
            vertices.Add(position);
            if (!cells.TryGetValue(cell, out var own))
            {
                own = new List<int>(2);
                cells.Add(cell, own);
            }
            own.Add(index);
            return index;
        }

        /// <summary>The length of the Newell normal, which equals twice the polygon area.</summary>
        private static float NewellNormalLength(List<int> face, List<Vector3> vertices)
        {
            float nx = 0f, ny = 0f, nz = 0f;
            int n = face.Count;
            for (int i = 0; i < n; i++)
            {
                var c = vertices[face[i]];
                var d = vertices[face[(i + 1) % n]];
                nx += (c.y - d.y) * (c.z + d.z);
                ny += (c.z - d.z) * (c.x + d.x);
                nz += (c.x - d.x) * (c.y + d.y);
            }
            return Mathf.Sqrt(nx * nx + ny * ny + nz * nz);
        }
    }
}

#endif
