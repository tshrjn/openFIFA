using System;
using System.Collections.Generic;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Multigrid cloth topology buffers for Tiny-NeDO (22.5 KB v2 / 26.8 KB v3 FP16 neural cloth optimizer).
    /// Adapted from wrong-nebula/tinyNeDO (Apache-2.0) to extract 3D garment submeshes encoded by
    /// tools/blender/athlete_cloth.py (Vertex Color G > 0.25 = cloth, R > 0.5 = pinned).
    /// </summary>
    public struct TinyNedoTopology
    {
        public int FullVertexCount;
        public uint[] ClothToFullMap;     // [N_cloth] -> representative vertex index in full Athlete_LOD0 mesh
        public uint[] ScatterMap;         // [N_garment * 2] (full vertex, cloth particle): every garment vertex, split copies included
        public byte[] GarmentKind;        // [N_cloth]: 1 = jersey, 2 = shorts
        public Vector4[] Positions;       // (x, y, z, mass) in local/world init space
        public float[] Pinned;            // [N_cloth] (1 = pinned to bone, 0 = free cloth)
        public uint[] Faces;              // [F * 4]
        public Vector4[] FaceDmInv;       // [F]
        public float[] FaceArea;          // [F]
        public uint[] Hinges;             // [H * 4]
        public float[] HingeWeights;      // [H]
        public uint[] CsrRowPtr;          // [N_cloth + 1]
        public uint[] CsrNeighbors;       // [nnz]
        public uint[] ClusterId;          // [N_cloth]
        public float[] ClusterInvSize;    // [C]
        public uint[] CoarseRowPtr;       // [C + 1]
        public uint[] CoarseNeighbors;    // [c_nnz]
        // Tiny-NeDO v3 Level-2 Super-Cluster V-Cycle (~8 coarse clusters per super-cluster)
        public uint[] SuperId;            // [C]
        public float[] SuperInvSize;      // [S]
        public uint[] SuperRowPtr;        // [S + 1]
        public uint[] SuperNeighbors;     // [s_nnz]
        public bool IsValid => Positions != null && Positions.Length > 0 && FaceArea != null && FaceArea.Length > 0;
    }

    /// <summary>
    /// Extracts the 3D jersey &amp; shorts cloth graph from an Athlete mesh into Tiny-NeDO multigrid buffers
    /// (CSR 1-ring + ~16-vertex coarse V-cycle clusters + local tangent Dm^-1 + dihedral hinges).
    /// </summary>
    public static class TinyNedoMeshBuilder
    {
        private const float WeldScale = 1e5f; // 0.01 mm: split copies share the exact position

        public static TinyNedoTopology BuildFromGarmentMesh(
            Mesh mesh,
            Transform localToWorld = null,
            float density = 0.18f,
            float bendingStiffness = 1.6e-4f,
            int targetClusterSize = 16)
        {
            var result = new TinyNedoTopology();
            if (mesh == null || !mesh.isReadable) return result;

            var verts = mesh.vertices;
            var tris = mesh.triangles;
            var colors = mesh.colors;
            if (verts == null || verts.Length == 0 || tris == null || tris.Length < 3) return result;

            int fullN = verts.Length;
            result.FullVertexCount = fullN;
            bool hasColors = colors != null && colors.Length == fullN;

            // 1. Identify cloth vertices (Vertex Color G > 0.25 and exterior A > 0.5).
            //    When no garment colors exist (unit tests with standalone cloth grids), use all vertices.
            var fullToCloth = new int[fullN];
            for (int i = 0; i < fullN; i++) fullToCloth[i] = -1;

            var clothToFull = new List<uint>(fullN / 3);
            var garmentKind = new List<byte>(fullN / 3);
            var pinnedList = new List<float>(fullN / 3);
            var posList = new List<Vector3>(fullN / 3);
            var scatter = new List<uint>(fullN);
            // Unity splits a garment vertex wherever its UVs differ (side, shoulder and sleeve seams). The copies must be
            // one particle, or every panel would simulate as its own sheet and the kit would open along its seams.
            var welded = new Dictionary<(int, int, int, byte), int>(fullN / 3);

            bool filterByGarmentTag = false;
            if (hasColors)
            {
                bool hasBody = false, hasCloth = false;
                for (int i = 0; i < fullN; i++)
                {
                    if (colors[i].g < 0.15f) hasBody = true;
                    else if (colors[i].g > 0.75f) hasCloth = true;
                    if (hasBody && hasCloth) { filterByGarmentTag = true; break; }
                }
            }

            for (int i = 0; i < fullN; i++)
            {
                if (filterByGarmentTag && colors[i].g <= 0.25f) continue;
                byte kind = (hasColors && colors[i].g > 0.75f) ? (byte)1 : (byte)2;
                bool pin = hasColors && colors[i].r > 0.5f;
                var key = (Mathf.RoundToInt(verts[i].x * WeldScale), Mathf.RoundToInt(verts[i].y * WeldScale),
                    Mathf.RoundToInt(verts[i].z * WeldScale), kind);
                if (welded.TryGetValue(key, out int ci))
                {
                    fullToCloth[i] = ci;
                    if (pin) pinnedList[ci] = 1f;
                    scatter.Add((uint)i);
                    scatter.Add((uint)ci);
                    continue;
                }
                ci = clothToFull.Count;
                welded.Add(key, ci);
                fullToCloth[i] = ci;
                scatter.Add((uint)i);
                scatter.Add((uint)ci);
                clothToFull.Add((uint)i);
                garmentKind.Add(kind);
                pinnedList.Add(pin ? 1f : 0f);
                posList.Add(localToWorld != null ? localToWorld.TransformPoint(verts[i]) : verts[i]);
            }

            int N = clothToFull.Count;
            if (N == 0) return result;

            // 2. Collect triangles belonging entirely to the cloth submesh.
            var faceIndices = new List<int>(tris.Length / 2);
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = fullToCloth[tris[t]];
                int b = fullToCloth[tris[t + 1]];
                int c = fullToCloth[tris[t + 2]];
                if (a >= 0 && b >= 0 && c >= 0 && a != b && b != c && c != a)
                {
                    faceIndices.Add(a);
                    faceIndices.Add(b);
                    faceIndices.Add(c);
                }
            }
            int F = faceIndices.Count / 3;
            if (F == 0) return result;

            var faces = new uint[F * 4];
            var faceDmInv = new Vector4[F];
            var faceArea = new float[F];
            var massAcc = new float[N];
            var adj = new HashSet<int>[N];
            for (int i = 0; i < N; i++) adj[i] = new HashSet<int> { i };

            var edgeMap = new Dictionary<long, List<(int opp, float area, int lo, int hi)>>(F * 2);

            for (int fi = 0; fi < F; fi++)
            {
                int i0 = faceIndices[fi * 3 + 0];
                int i1 = faceIndices[fi * 3 + 1];
                int i2 = faceIndices[fi * 3 + 2];
                faces[fi * 4 + 0] = (uint)i0;
                faces[fi * 4 + 1] = (uint)i1;
                faces[fi * 4 + 2] = (uint)i2;
                faces[fi * 4 + 3] = 0u;

                Vector3 a = posList[i1] - posList[i0];
                Vector3 b = posList[i2] - posList[i0];
                float l1 = a.magnitude;
                Vector3 u1 = l1 > 1e-6f ? a / l1 : Vector3.right;
                float proj = Vector3.Dot(b, u1);
                float h = (b - proj * u1).magnitude;
                float area = 0.5f * l1 * h;
                faceArea[fi] = area;

                if (l1 > 1e-5f && h > 1e-5f)
                    faceDmInv[fi] = new Vector4(1f / l1, 0f, -proj / (l1 * h), 1f / h);

                float triMass = (density * area) / 3f;
                massAcc[i0] += triMass;
                massAcc[i1] += triMass;
                massAcc[i2] += triMass;

                int[] uArr = { i0, i1, i2 };
                int[] vArr = { i1, i2, i0 };
                int[] oArr = { i2, i0, i1 };
                for (int e = 0; e < 3; e++)
                {
                    int u = uArr[e], v = vArr[e], opp = oArr[e];
                    adj[u].Add(v);
                    adj[v].Add(u);
                    int lo = Math.Min(u, v), hi = Math.Max(u, v);
                    long key = ((long)lo << 32) | (uint)hi;
                    if (!edgeMap.TryGetValue(key, out var list))
                    {
                        list = new List<(int, float, int, int)>(2);
                        edgeMap[key] = list;
                    }
                    list.Add((opp, area, lo, hi));
                }
            }

            float avgMass = 0f;
            for (int i = 0; i < N; i++) avgMass += massAcc[i];
            avgMass = Mathf.Max(avgMass / N, 1e-4f);

            var positions = new Vector4[N];
            for (int i = 0; i < N; i++)
            {
                Vector3 p = posList[i];
                positions[i] = new Vector4(p.x, p.y, p.z, Mathf.Max(massAcc[i], avgMass * 0.25f));
            }

            // 3. Build dihedral bending hinges across shared interior edges.
            var hingesList = new List<uint>(edgeMap.Count * 4);
            var hingeWList = new List<float>(edgeMap.Count);
            foreach (var list in edgeMap.Values)
            {
                if (list.Count != 2) continue;
                var e0 = list[0];
                var e1 = list[1];
                float edgeLen = (posList[e0.hi] - posList[e0.lo]).magnitude;
                float areaSum = e0.area + e1.area;
                if (edgeLen < 1e-5f || areaSum < 1e-7f) continue;
                float weight = bendingStiffness * (3f * edgeLen * edgeLen) / areaSum;
                hingesList.Add((uint)e0.opp);
                hingesList.Add((uint)e1.opp);
                hingesList.Add((uint)e0.lo);
                hingesList.Add((uint)e0.hi);
                hingeWList.Add(weight);
            }

            // 4. Build CSR 1-ring graph.
            var csrRow = new uint[N + 1];
            var csrNbr = new List<uint>(N * 7);
            for (int i = 0; i < N; i++)
            {
                csrRow[i] = (uint)csrNbr.Count;
                foreach (int nb in adj[i]) csrNbr.Add((uint)nb);
            }
            csrRow[N] = (uint)csrNbr.Count;

            // 5. Build greedy BFS coarse clusters (~targetClusterSize verts per cluster) for the V-cycle.
            var clusterId = new uint[N];
            var assigned = new bool[N];
            var clusterSizes = new List<int>();
            var queue = new Queue<int>(targetClusterSize * 2);

            for (int seed = 0; seed < N; seed++)
            {
                if (assigned[seed]) continue;
                uint cid = (uint)clusterSizes.Count;
                int count = 0;
                queue.Clear();
                queue.Enqueue(seed);
                assigned[seed] = true;
                while (queue.Count > 0 && count < targetClusterSize)
                {
                    int u = queue.Dequeue();
                    clusterId[u] = cid;
                    count++;
                    foreach (int nb in adj[u])
                    {
                        if (!assigned[nb] && count + queue.Count < targetClusterSize)
                        {
                            assigned[nb] = true;
                            queue.Enqueue(nb);
                        }
                    }
                }
                while (queue.Count > 0)
                {
                    int u = queue.Dequeue();
                    clusterId[u] = cid;
                    count++;
                }
                clusterSizes.Add(count);
            }

            int C = clusterSizes.Count;
            var clusterInvSize = new float[C];
            var coarseAdj = new HashSet<int>[C];
            for (int c = 0; c < C; c++)
            {
                clusterInvSize[c] = 1f / Mathf.Max(clusterSizes[c], 1);
                coarseAdj[c] = new HashSet<int> { c };
            }
            for (int i = 0; i < N; i++)
            {
                int ci = (int)clusterId[i];
                foreach (int nb in adj[i])
                {
                    int cj = (int)clusterId[nb];
                    if (ci != cj)
                    {
                        coarseAdj[ci].Add(cj);
                        coarseAdj[cj].Add(ci);
                    }
                }
            }
            var coarseRow = new uint[C + 1];
            var coarseNbr = new List<uint>(C * 7);
            for (int c = 0; c < C; c++)
            {
                coarseRow[c] = (uint)coarseNbr.Count;
                foreach (int nb in coarseAdj[c]) coarseNbr.Add((uint)nb);
            }
            coarseRow[C] = (uint)coarseNbr.Count;

            // 6. Build Level-2 Super-Clusters (~8 coarse clusters each) for Tiny-NeDO v3 V-Cycle!
            const int targetSuperSize = 8;
            var superId = new uint[C];
            var cAssigned = new bool[C];
            var superSizes = new List<int>();
            var cQueue = new Queue<int>(targetSuperSize * 2);
            for (int seed = 0; seed < C; seed++)
            {
                if (cAssigned[seed]) continue;
                uint sid = (uint)superSizes.Count;
                int count = 0;
                cQueue.Clear();
                cQueue.Enqueue(seed);
                cAssigned[seed] = true;
                while (cQueue.Count > 0 && count < targetSuperSize)
                {
                    int u = cQueue.Dequeue();
                    superId[u] = sid;
                    count++;
                    foreach (int nb in coarseAdj[u])
                    {
                        if (!cAssigned[nb] && count + cQueue.Count < targetSuperSize)
                        {
                            cAssigned[nb] = true;
                            cQueue.Enqueue(nb);
                        }
                    }
                }
                while (cQueue.Count > 0)
                {
                    int u = cQueue.Dequeue();
                    superId[u] = sid;
                    count++;
                }
                superSizes.Add(count);
            }
            int S = superSizes.Count;
            var superInvSize = new float[S];
            var superAdj = new HashSet<int>[S];
            for (int s = 0; s < S; s++)
            {
                superInvSize[s] = 1f / Mathf.Max(superSizes[s], 1);
                superAdj[s] = new HashSet<int> { s };
            }
            for (int c = 0; c < C; c++)
            {
                int si = (int)superId[c];
                foreach (int nb in coarseAdj[c])
                {
                    int sj = (int)superId[nb];
                    if (si != sj)
                    {
                        superAdj[si].Add(sj);
                        superAdj[sj].Add(si);
                    }
                }
            }
            var superRow = new uint[S + 1];
            var superNbr = new List<uint>(S * 7);
            for (int s = 0; s < S; s++)
            {
                superRow[s] = (uint)superNbr.Count;
                foreach (int nb in superAdj[s]) superNbr.Add((uint)nb);
            }
            superRow[S] = (uint)superNbr.Count;

            result.ClothToFullMap = clothToFull.ToArray();
            result.ScatterMap = scatter.ToArray();
            result.GarmentKind = garmentKind.ToArray();
            result.Positions = positions;
            result.Pinned = pinnedList.ToArray();
            result.Faces = faces;
            result.FaceDmInv = faceDmInv;
            result.FaceArea = faceArea;
            result.Hinges = hingesList.ToArray();
            result.HingeWeights = hingeWList.ToArray();
            result.CsrRowPtr = csrRow;
            result.CsrNeighbors = csrNbr.ToArray();
            result.ClusterId = clusterId;
            result.ClusterInvSize = clusterInvSize;
            result.CoarseRowPtr = coarseRow;
            result.CoarseNeighbors = coarseNbr.ToArray();
            result.SuperId = superId;
            result.SuperInvSize = superInvSize;
            result.SuperRowPtr = superRow;
            result.SuperNeighbors = superNbr.ToArray();
            return result;
        }
    }
}
