// Colossal.Core, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null
// Colossal.GizmosSystem
// Decompiled with ICSharpCode.Decompiler 8.1.1.7464
// V350: Added AddLine() and AddFilledPolygon() for P+R Zone visualization

using System.Collections.Generic;
using System.IO;
using Colossal.Mathematics;
using Game;
using Game.Prefabs;
using Game.Rendering;
using Game.Simulation;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace C2VM.TrafficToolEssentials.Systems.Overlay
{
    public partial class RenderSystem : GameSystemBase
    {
        public const int kIconWidth = 256;

        public const int kIconHeight = 256;

        // V400.57: Overlay height offset — must be above terrain to avoid z-fighting
        // CS2 terrain can be 0-1000m+, 5m ensures visibility on most maps
        private const float OVERLAY_HEIGHT = 2f;                      // V401.95: Drastisch reduziert — Mesh direkt am Terrain, minimales Schweben

        private const float LINE_SEGMENT_LENGTH = 4f;  // V401.85: Segment length for terrain-following lines
        private const float EDGE_SUBDIVISION_LENGTH = 6f;  // V401.96: Performance-Kompromiss (war 3f, nicht zu grob)
        // V401.87: Triangle subdivision for terrain-conforming fill
        private const float TRIANGLE_SUBDIVISION_THRESHOLD = 5f;   // V402.4: Feinere Basis-Triangles
        private const int MAX_SUBDIVISION_DEPTH = 4;               // V402.4: Mehr Tiefe für steile Hänge
        private const int MAX_TRIANGLES_PER_ZONE = 4096;           // V402.4: Große Zonen erlauben
        // V401.93: Height difference threshold für Subdivision bei steilen Hängen
        private const float HEIGHT_DIFF_THRESHOLD = 0.75f;         // V402.4: Aggressiver bei Steigung

        public enum Icon : uint
        {
            TrafficLightWrench = 0,

            TrafficLightLink = 1,

            TrafficLight = 2
        }

        private PrefabSystem m_PrefabSystem;

        private MaterialPropertyBlock m_Block;

        private Mesh m_LineMesh;

        private Material m_LineMaterial;

        private List<Color> m_LineColors;

        private List<int> m_LineIndices;

        private List<Vector3> m_LineVertices;

        private Mesh m_IconMesh;

        private Material m_IconMaterial;

        private uint[] m_IconArgsArray;

        private ComputeBuffer m_IconArgsBuffer;

        private ComputeBuffer m_IconComputeBuffer;

        private int m_IconComputeBufferID;

        private Texture2DArray m_IconTextureArray;

        private Bounds m_IconBounds;

        private List<NotificationIconBufferSystem.InstanceData> m_IconInstanceData;

        private Vector3 m_CameraPosition;

        // V402.7: m_PreviewPolygonCache entfernt (Preview nutzt jetzt nur Outlines, keine Tessellation)

        // V402.4: Inkrementelle Subdivision — max Iterationen pro Frame
        private const int SUBDIVISION_ITERATIONS_PER_FRAME = 64;
        private bool m_SubdivisionInProgress = false;
        private int m_SubdivisionProcessIndex = 0;
        private int m_SubdivisionTriangleCount = 0;
        private int m_SubdivisionBaseIndex = 0;  // V402.4.1: Cached baseIndex für Fortsetzung

        // V401.81: Terrain-following overlay — Systems + cached per-frame height data
        private TerrainSystem m_TerrainSystem;
        private TerrainHeightData m_HeightData;
        private bool m_HeightDataCached;

        // V401.86: Ear-clipping buffers (reusable, no per-frame allocation)
        private List<float3> m_SubdivisionCache = new List<float3>(256);
        private List<int> m_EarClipIndices = new List<int>(64);
        // V401.87: Triangle subdivision buffers
        private List<int> m_PendingTriangles = new List<int>(256);
        private List<int> m_FinalTriangles = new List<int>(512);
        private Dictionary<long, int> m_MidpointCache = new Dictionary<long, int>(128);

        protected override void OnCreate()
        {
            base.OnCreate();

            m_PrefabSystem = base.World.GetOrCreateSystemManaged<PrefabSystem>();
            // V401.81: Terrain-following overlay
            m_TerrainSystem = base.World.GetOrCreateSystemManaged<TerrainSystem>();

            m_Block = new MaterialPropertyBlock();
            m_LineColors = new(128);
            m_LineVertices = new(128);
            m_LineIndices = new(384);
            m_LineMesh = new Mesh();
            m_LineMesh.hideFlags = HideFlags.HideAndDontSave;
            m_LineMesh.indexFormat = IndexFormat.UInt32;
            m_LineMesh.MarkDynamic();
            // V400.81: Shader mit Fallback-Chain für CS2 Kompatibilität
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                shader = Shader.Find("UI/Default");
            }
            if (shader == null)
            {
                shader = Shader.Find("Hidden/InternalColored");
            }
            if (shader == null)
            {
                // Letzter Fallback: Original-Shader (kein Alpha-Support, aber besser als Crash)
                shader = Shader.Find("Coherent/ViewShader");
                Mod.LogWarn("[RenderSystem] V400.81: Transparent shader not found, using Coherent/ViewShader (no alpha support)");
            }
            if (shader == null)
            {
                Mod.LogError("[RenderSystem] V400.81: No shader found! Overlay will not render.");
            }
            m_LineMaterial = shader != null ? new Material(shader) : null;

            IconSetup();

            RenderPipelineManager.beginContextRendering += Render;
        }

        protected unsafe void IconSetup()
        {
            m_IconInstanceData = [];
            m_IconArgsArray = new uint[5];
            m_IconArgsBuffer = new ComputeBuffer(1, m_IconArgsArray.Length * 4, ComputeBufferType.IndirectArguments);

            var iconValues = System.Enum.GetValues(typeof(Icon));
            m_IconTextureArray = new Texture2DArray(kIconWidth, kIconHeight, iconValues.Length, TextureFormat.ARGB32, mipChain: true);
            foreach (Icon icon in iconValues)
            {
                var iconTexture = new Texture2D(kIconWidth, kIconHeight);
                string imageResourceName = $"C2VM.TrafficToolEssentials.Resources.Textures.Icons.{System.Enum.GetName(typeof(Icon), icon)}.png";
                using Stream imageStream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(imageResourceName);
                if (imageStream != null)
                {
                    byte[] image = new byte[imageStream.Length];
                    imageStream.Read(image, 0, image.Length);
                    ImageConversion.LoadImage(iconTexture, image);
                }
                else
                {
                    Mod.LogError($"{imageResourceName} does not exist.");
                }
                Graphics.CopyTexture(iconTexture, 0, m_IconTextureArray, (int)icon);
                Object.Destroy(iconTexture);
            }

            var configurationQuery = GetEntityQuery(ComponentType.ReadOnly<IconConfigurationData>());
            var singletonEntity = configurationQuery.GetSingletonEntity();
            var prefab = m_PrefabSystem.GetPrefab<IconConfigurationPrefab>(singletonEntity);
            m_IconMaterial = new Material(prefab.m_Material);
            m_IconMaterial.mainTexture = m_IconTextureArray;

            m_IconMesh = new Mesh();
            m_IconMesh.vertices = new Vector3[4]
            {
                new Vector3(-1f, -1f, 0f),
                new Vector3(-1f, 1f, 0f),
                new Vector3(1f, 1f, 0f),
                new Vector3(1f, -1f, 0f)
            };
            m_IconMesh.uv = new Vector2[4]
            {
                new Vector2(0f, 0f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
                new Vector2(1f, 0f)
            };
            m_IconMesh.triangles = new int[6] { 0, 1, 2, 2, 3, 0 };

            m_IconArgsArray[0] = m_IconMesh.GetIndexCount(0);
            m_IconArgsArray[1] = (uint)m_IconInstanceData.Count;
            m_IconArgsArray[2] = m_IconMesh.GetIndexStart(0);
            m_IconArgsArray[3] = m_IconMesh.GetBaseVertex(0);
            m_IconArgsArray[4] = 0u;

            m_IconComputeBufferID = Shader.PropertyToID("instanceBuffer");
            m_IconComputeBuffer = new ComputeBuffer(64, sizeof(NotificationIconBufferSystem.InstanceData), ComputeBufferType.Default, ComputeBufferMode.Dynamic);

            ClearIconList(); // Reset m_IconBounds
        }

        protected override void OnDestroy()
        {
            RenderPipelineManager.beginContextRendering -= Render;

            Object.Destroy(m_LineMesh);
            Object.Destroy(m_LineMaterial);
            Object.Destroy(m_IconMesh);
            Object.Destroy(m_IconMaterial);
            Object.Destroy(m_IconTextureArray);
            m_IconArgsBuffer.Release();
            m_IconComputeBuffer.Release();

            // V401.86: Ear-clipping cleanup
            m_SubdivisionCache?.Clear();
            m_SubdivisionCache = null;
            m_EarClipIndices?.Clear();
            m_EarClipIndices = null;
            // V401.87: Triangle subdivision buffers
            m_PendingTriangles?.Clear();
            m_PendingTriangles = null;
            m_FinalTriangles?.Clear();
            m_FinalTriangles = null;
            m_MidpointCache?.Clear();
            m_MidpointCache = null;
        }

        protected override void OnUpdate()
        {
        }

        private void Render(ScriptableRenderContext context, List<Camera> cameras)
        {
            foreach (Camera camera in cameras)
            {
                if (camera.cameraType == CameraType.Game)
                {
                    // V400.81: Null-Check für Material (falls alle Shader-Fallbacks fehlschlagen)
                    if (m_LineMesh.subMeshCount > 0 && m_LineMaterial != null)
                    {
                        Graphics.DrawMesh(m_LineMesh, Matrix4x4.identity, m_LineMaterial, 0, camera, 0, m_Block, castShadows: false, receiveShadows: false);
                    }
                    if (m_IconInstanceData.Count > 0)
                    {
                        var cameraPosition = camera.transform.position;
                        if (!m_CameraPosition.Equals(cameraPosition))
                        {
                            m_CameraPosition = cameraPosition;
                            float distance = math.distance(m_IconBounds.center, m_CameraPosition);
                            for (int i = 0; i < m_IconInstanceData.Count; i++)
                            {
                                var icon = m_IconInstanceData[i];
                                icon.m_Distance = distance;
                                m_IconInstanceData[i] = icon;
                            }
                            m_IconArgsArray[1] = (uint)m_IconInstanceData.Count;
                            m_IconArgsBuffer.SetData(m_IconArgsArray);
                            m_IconComputeBuffer.SetData(m_IconInstanceData, 0, 0, m_IconInstanceData.Count);
                            m_IconMaterial.SetBuffer(m_IconComputeBufferID, m_IconComputeBuffer);
                        }
                        Graphics.DrawMeshInstancedIndirect(m_IconMesh, 0, m_IconMaterial, m_IconBounds, m_IconArgsBuffer, 0, null, ShadowCastingMode.Off, receiveShadows: false, 0, camera);
                    }
                }
            }
        }

        public void AddBezier(Bezier4x3 bezier, Color color, float length = 1f, float thickness = 0.25f)
        {
            // V421.07: Mehr Segmente für glattere Kurven (6-28 statt 4-16)
            int segmentCount = (int)math.min(math.max(6f, length * 3f), 28f);
            int maxSegmentIndex = segmentCount - 1;
            int verticesCount = m_LineVertices.Count;
            Vector3 p1 = new(), p2 = new(), v1 = new(), v2 = new();
            for (int i = 0; i < maxSegmentIndex; i++)
            {
                p1 = MathUtils.Position(bezier, (float)i / maxSegmentIndex);
                p2 = MathUtils.Position(bezier, (float)(i + 1) / maxSegmentIndex);
                v1 = Quaternion.AngleAxis(-90, Vector3.up) * (p2 - p1).normalized * thickness;
                v2 = v1 * -1.0f;
                // V421.05: Terrain-Following für Bezier-Kurven
                // Problem: Bei steilen Hängen kann Bezier-Interpolation unter Terrain liegen
                // Lösung: Anheben auf Terrain-Niveau, aber maximal 0.5m über Bezier-Y
                // Das verhindert sowohl Verschwinden im Terrain als auch Schweben in der Luft
                float terrain1 = SampleRawTerrainHeight(p1);
                float terrain2 = SampleRawTerrainHeight(p2);
                float corrected1 = math.min(math.max(p1.y, terrain1), p1.y + 0.5f);
                float corrected2 = math.min(math.max(p2.y, terrain2), p2.y + 0.5f);
                p1.y = corrected1 + 0.15f;
                p2.y = corrected2 + 0.15f;
                m_LineVertices.Add(p1 + v1);
                m_LineVertices.Add(p1 + v2);
                m_LineColors.Add(color);
                m_LineColors.Add(color);
            }
            m_LineVertices.Add(p2 + v1);
            m_LineVertices.Add(p2 + v2);
            m_LineColors.Add(color);
            m_LineColors.Add(color);
            for (int i = 0; i < maxSegmentIndex; i++)
            {
                m_LineIndices.Add(verticesCount + i * 2);
                m_LineIndices.Add(verticesCount + i * 2 + 1);
                m_LineIndices.Add(verticesCount + i * 2 + 2);
                m_LineIndices.Add(verticesCount + i * 2 + 1);
                m_LineIndices.Add(verticesCount + i * 2 + 2);
                m_LineIndices.Add(verticesCount + i * 2 + 3);
            }
        }

        /// <summary>
        /// V443.38 (GW-Dashboard Phasen-Overlay): Ring (Kreis-KONTUR) um eine Kreuzung — Marker fuer
        /// Referenz / 0s-Korridor / Mitglied / Auswahl. Hoehe je Stuetzpunkt wie AddBezier: Node-Hoehe,
        /// auf Terrain angehoben, aber maximal +0.5 m darueber (Bruecken bleiben auf Bruecken-Niveau),
        /// +0.15 m Lift gegen Z-Fighting. 40 Segmente = glatt bis ~40 m Radius.
        /// </summary>
        public void AddRing(float3 center, float radius, float thickness, Color color)
        {
            const int segments = 40;
            int verticesCount = m_LineVertices.Count;
            float rIn = math.max(0.1f, radius - thickness * 0.5f);
            float rOut = radius + thickness * 0.5f;
            for (int i = 0; i < segments; i++)
            {
                float ang = (float)i / segments * math.PI * 2f;
                float cs = math.cos(ang), sn = math.sin(ang);
                Vector3 pIn = new Vector3(center.x + cs * rIn, center.y, center.z + sn * rIn);
                Vector3 pOut = new Vector3(center.x + cs * rOut, center.y, center.z + sn * rOut);
                float tIn = SampleRawTerrainHeight(pIn);
                float tOut = SampleRawTerrainHeight(pOut);
                pIn.y = math.min(math.max(pIn.y, tIn), pIn.y + 0.5f) + 0.15f;
                pOut.y = math.min(math.max(pOut.y, tOut), pOut.y + 0.5f) + 0.15f;
                m_LineVertices.Add(pIn);
                m_LineVertices.Add(pOut);
                m_LineColors.Add(color);
                m_LineColors.Add(color);
            }
            for (int i = 0; i < segments; i++)
            {
                int a = verticesCount + i * 2;
                int b = verticesCount + ((i + 1) % segments) * 2;
                m_LineIndices.Add(a);
                m_LineIndices.Add(a + 1);
                m_LineIndices.Add(b);
                m_LineIndices.Add(a + 1);
                m_LineIndices.Add(b + 1);
                m_LineIndices.Add(b);
            }
        }

        public void AddBounds(Bounds3 bounds, Color color, float scale = 1f)
        {
            Vector3 centre = (bounds.min + bounds.max) / 2;
            Vector3 vector = (centre - (Vector3)bounds.min) * scale;
            Quaternion quaternion = Quaternion.AngleAxis(10, Vector3.up);
            int verticesCount = m_LineVertices.Count;
            m_LineVertices.Add(centre);
            m_LineColors.Add(color);
            for (int i = 0; i < 36; i++)
            {
                vector = quaternion * vector;
                m_LineVertices.Add(centre + vector);
                m_LineColors.Add(color);
                m_LineIndices.Add(verticesCount);
                m_LineIndices.Add(verticesCount + i);
                m_LineIndices.Add(verticesCount + (i < 35 ? i : 0) + 1);
            }
        }

        /// <summary>
        /// V350: Draw a simple line between two points with thickness
        /// </summary>
        public void AddLine(float3 start, float3 end, Color color, float thickness = 1.5f)
        {
            int verticesCount = m_LineVertices.Count;
            
            Vector3 direction = (Vector3)(end - start);
            if (direction.sqrMagnitude < 0.001f) return;
            
            // Get perpendicular vector for line thickness (on XZ plane)
            Vector3 perpendicular = Quaternion.AngleAxis(90, Vector3.up) * direction.normalized * thickness;
            
            // Four corners of the line quad
            Vector3 startPos = (Vector3)start;
            Vector3 endPos = (Vector3)end;
            
            // V401.81: Terrain-following height (was: += OVERLAY_HEIGHT)
            startPos.y = SampleTerrainHeight(start);
            endPos.y = SampleTerrainHeight(end);
            
            m_LineVertices.Add(startPos + perpendicular);
            m_LineVertices.Add(startPos - perpendicular);
            m_LineVertices.Add(endPos + perpendicular);
            m_LineVertices.Add(endPos - perpendicular);
            
            m_LineColors.Add(color);
            m_LineColors.Add(color);
            m_LineColors.Add(color);
            m_LineColors.Add(color);
            
            // Two triangles for the quad
            m_LineIndices.Add(verticesCount + 0);
            m_LineIndices.Add(verticesCount + 1);
            m_LineIndices.Add(verticesCount + 2);
            
            m_LineIndices.Add(verticesCount + 1);
            m_LineIndices.Add(verticesCount + 3);
            m_LineIndices.Add(verticesCount + 2);
        }
        
        /// <summary>
        /// V350: Draw a circle marker at a position
        /// </summary>
        public void AddCircleMarker(float3 position, Color color, float radius = 3f)
        {
            const int segments = 12;  // V400.84: Reduziert für Performance (war 24)
            int verticesCount = m_LineVertices.Count;
            
            Vector3 center = (Vector3)position;
            center.y = SampleTerrainHeight(position); // V401.81: Terrain-following
            
            // Center vertex
            m_LineVertices.Add(center);
            m_LineColors.Add(color);
            
            // Circle vertices
            for (int i = 0; i < segments; i++)
            {
                float angle = (float)i / segments * math.PI * 2f;
                Vector3 point = center + new Vector3(
                    math.cos(angle) * radius,
                    0f,
                    math.sin(angle) * radius
                );
                m_LineVertices.Add(point);
                m_LineColors.Add(color);
            }
            
            // Triangle fan
            for (int i = 0; i < segments; i++)
            {
                m_LineIndices.Add(verticesCount); // Center
                m_LineIndices.Add(verticesCount + 1 + i);
                m_LineIndices.Add(verticesCount + 1 + ((i + 1) % segments));
            }
        }
        
        /// <summary>
        /// V357: Overload with (position, radius, color) parameter order
        /// </summary>
        public void AddCircleMarker(float3 position, float radius, Color color)
        {
            AddCircleMarker(position, color, radius);
        }
        
        /// <summary>
        /// V401.85: Draw a line that follows terrain height.
        /// Subdivides long lines into segments for smooth terrain conformity.
        /// </summary>
        public void AddTerrainLine(float3 start, float3 end, Color color, float thickness = 1.5f)
        {
            float distance = math.distance(start, end);

            // Kurze Linien: keine Subdivision nötig
            if (distance <= LINE_SEGMENT_LENGTH * 1.5f)
            {
                AddLine(start, end, color, thickness);
                return;
            }

            // Lange Linien: in Segmente unterteilen
            int segments = Mathf.CeilToInt(distance / LINE_SEGMENT_LENGTH);

            float3 currentPoint = start;
            for (int i = 1; i <= segments; i++)
            {
                float t = (float)i / segments;
                float3 nextPoint = math.lerp(start, end, t);

                AddLine(currentPoint, nextPoint, color, thickness);
                currentPoint = nextPoint;
            }
        }

        /// <summary>
        /// V401.88: Like AddLine, but renders into arbitrary vertex/index/color buffers.
        /// Used for building cached outline meshes.
        /// </summary>
        private void AddLineToBuffer(float3 start, float3 end, Color color, float thickness,
            List<Vector3> vertices, List<int> indices, List<Color> colors)
        {
            int verticesCount = vertices.Count;

            Vector3 direction = (Vector3)(end - start);
            if (direction.sqrMagnitude < 0.001f) return;

            Vector3 perpendicular = Quaternion.AngleAxis(90, Vector3.up) * direction.normalized * thickness;

            Vector3 startPos = (Vector3)start;
            Vector3 endPos = (Vector3)end;

            startPos.y = SampleTerrainHeight(start);
            endPos.y = SampleTerrainHeight(end);

            vertices.Add(startPos + perpendicular);
            vertices.Add(startPos - perpendicular);
            vertices.Add(endPos + perpendicular);
            vertices.Add(endPos - perpendicular);

            colors.Add(color);
            colors.Add(color);
            colors.Add(color);
            colors.Add(color);

            indices.Add(verticesCount + 0);
            indices.Add(verticesCount + 1);
            indices.Add(verticesCount + 2);

            indices.Add(verticesCount + 1);
            indices.Add(verticesCount + 3);
            indices.Add(verticesCount + 2);
        }

        /// <summary>
        /// V401.88: Like AddTerrainLine, but renders into arbitrary buffers (for cached outline mesh).
        /// Subdivides long lines into segments for smooth terrain conformity.
        /// </summary>
        public void AddTerrainLineToBuffer(float3 start, float3 end, Color color, float thickness,
            List<Vector3> vertices, List<int> indices, List<Color> colors)
        {
            float distance = math.distance(start, end);

            if (distance <= LINE_SEGMENT_LENGTH * 1.5f)
            {
                AddLineToBuffer(start, end, color, thickness, vertices, indices, colors);
                return;
            }

            int segments = Mathf.CeilToInt(distance / LINE_SEGMENT_LENGTH);

            float3 currentPoint = start;
            for (int i = 1; i <= segments; i++)
            {
                float t = (float)i / segments;
                float3 nextPoint = math.lerp(start, end, t);
                AddLineToBuffer(currentPoint, nextPoint, color, thickness, vertices, indices, colors);
                currentPoint = nextPoint;
            }
        }

        /// <summary>
        /// V401.86: Draw filled polygon using edge subdivision + ear clipping for terrain conformity.
        /// Single-layer rendering to avoid alpha artifacts.
        /// </summary>
        public void AddFilledPolygon(List<float3> points, Color fillColor, Color outlineColor, float outlineThickness = 2f)
        {
            if (points == null || points.Count < 3) return;

            // V402.4.1: isPreview=true um State-Konflikte mit Zone-Tessellation zu vermeiden
            TessellatePolygonEarClip(points, m_LineVertices, m_LineIndices, fillColor, m_LineColors, isPreview: true);

            // V401.85: Terrain-following outline
            for (int i = 0; i < points.Count; i++)
            {
                int next = (i + 1) % points.Count;
                AddTerrainLine(points[i], points[next], outlineColor, outlineThickness);
            }
        }

        /// <summary>
        /// V350: Draw polygon preview while drawing zone
        /// V402.7: Outline-only — tessellation fill removed (stripes handle fill via OverlayRenderSystem)
        /// </summary>
        public void AddPolygonPreview(List<float3> points, float3 previewPoint, Color lineColor, Color fillColor, float thickness = 2f)
        {
            if (points == null || points.Count == 0) return;

            // V357: Dark outline under main lines for better contrast
            Color outlineColor = new Color(0.05f, 0.1f, 0.2f, lineColor.a * 0.7f);
            float outlineThickness = thickness + 2f;

            // V401.85: Terrain-following outline
            for (int i = 0; i < points.Count - 1; i++)
            {
                AddTerrainLine(points[i], points[i + 1], outlineColor, outlineThickness);
            }

            // V401.85: Terrain-following main lines
            for (int i = 0; i < points.Count - 1; i++)
            {
                AddTerrainLine(points[i], points[i + 1], lineColor, thickness);
            }

            // V400.79: Epsilon-based check instead of .Equals(float3.zero)
            bool hasValidPreviewPoint = math.lengthsq(previewPoint) > 0.0001f;

            // Preview line from last point to mouse
            if (points.Count > 0 && hasValidPreviewPoint)
            {
                Color previewColor = new Color(lineColor.r, lineColor.g, lineColor.b, lineColor.a * 0.7f);
                AddTerrainLine(points[points.Count - 1], previewPoint, previewColor, thickness * 0.7f);

                if (points.Count >= 2)
                {
                    Color closingColor = new Color(lineColor.r, lineColor.g, lineColor.b, lineColor.a * 0.25f);
                    AddTerrainLine(previewPoint, points[0], closingColor, thickness * 0.4f);
                }
            }

            // V402.7: Tessellation fill entfernt — Preview zeigt nur Outlines.
            // Streifen-Fill wird vom DepotZoneToolSystem via OverlayRenderSystem gezeichnet.
        }

        public void BuildLineMesh()
        {
            m_LineMesh.Clear();
            m_LineMesh.SetVertices(m_LineVertices, 0, m_LineVertices.Count);
            m_LineMesh.SetColors(m_LineColors, 0, m_LineColors.Count);
            m_LineMesh.SetIndices(m_LineIndices, 0, m_LineIndices.Count, MeshTopology.Triangles, 0);
        }

        public void ClearLineMesh()
        {
            m_LineMesh.Clear();
            m_LineColors.Clear();
            m_LineIndices.Clear();
            m_LineVertices.Clear();
            // V401.81: Invalidate cached height data at start of each render cycle
            m_HeightDataCached = false;
        }

        /// <summary>
        /// V401.82: Ensures terrain/water height data is cached for this render cycle.
        /// Uses proven non-blocking pattern from ImageOverlayLite (algernon-A).
        /// </summary>
        /// <summary>
        /// V402.0: Simplified — only terrain height, no water.
        /// TerrainHeightData is blittable and Burst-compatible.
        /// </summary>
        private void EnsureHeightDataCached()
        {
            if (m_HeightDataCached) return;

            if (m_TerrainSystem == null)
            {
                return;
            }

            try
            {
                m_HeightData = m_TerrainSystem.GetHeightData(false);
                m_HeightDataCached = true;
            }
            catch (System.Exception e)
            {
                Mod.LogWarn($"[RenderSystem] V402.0: Failed to cache height data: {e.Message}");
                m_HeightDataCached = false;
            }
        }

        /// <summary>
        /// V402.0: Sample terrain height only (no water).
        /// Uses TerrainUtils which is Burst-compatible for future optimization.
        /// </summary>
        /// <summary>
        /// V402.4.2: Samples terrain height with defensive exception handling.
        /// Falls back to position.y + OVERLAY_HEIGHT if terrain sampling fails.
        /// </summary>
        private float SampleTerrainHeight(float3 position)
        {
            EnsureHeightDataCached();
            if (!m_HeightDataCached)
            {
                return position.y + OVERLAY_HEIGHT;
            }

            try
            {
                float height = TerrainUtils.SampleHeight(ref m_HeightData, position);
                return height + OVERLAY_HEIGHT;
            }
            catch
            {
                // V402.4.2: Fallback bei Terrain-Sampling-Fehler
                // Kann passieren bei: Terrain-Grenzen, ungeladenen Chunks, korrupten Daten
                return position.y + OVERLAY_HEIGHT;
            }
        }

        /// <summary>
        /// V421.05: Sample raw terrain height WITHOUT OVERLAY_HEIGHT offset.
        /// Used for Bezier curves that need to stay close to road surface.
        /// </summary>
        private float SampleRawTerrainHeight(float3 position)
        {
            EnsureHeightDataCached();
            if (!m_HeightDataCached)
            {
                return position.y;  // Fallback: use original Y
            }

            try
            {
                return TerrainUtils.SampleHeight(ref m_HeightData, position);
            }
            catch
            {
                return position.y;  // Fallback: use original Y
            }
        }

        /// <summary>
        /// V401.86: Single-layer terrain-following polygon fill using edge subdivision + ear clipping.
        /// Replaces grid tessellation to avoid double-layer alpha artifacts.
        /// </summary>
        private bool TessellatePolygonEarClip(
            List<float3> polygon,
            List<Vector3> outputVertices,
            List<int> outputIndices,
            Color color,
            List<Color> outputColors,
            bool isPreview = false)
        {
            if (polygon == null || polygon.Count < 3) return true;

            // V402.4.1: Bei laufender Subdivision direkt zur Subdivision springen!
            // Ear-Clipping und Vertex-Addition wurden beim ersten Aufruf bereits gemacht.
            if (m_SubdivisionInProgress && !isPreview)
            {
                bool continueComplete = SubdivideTrianglesForTerrain(
                    outputVertices, outputColors, color, m_SubdivisionBaseIndex, isPreview);

                if (continueComplete)
                {
                    for (int i = 0; i < m_FinalTriangles.Count; i++)
                    {
                        outputIndices.Add(m_FinalTriangles[i]);
                    }
                }

                return continueComplete;
            }

            // === Ab hier: ERSTER Aufruf — normaler Flow ===

            // === STEP 1: Edge Subdivision ===
            m_SubdivisionCache.Clear();
            float subdivLength = isPreview ? EDGE_SUBDIVISION_LENGTH * 1.5f : EDGE_SUBDIVISION_LENGTH;

            for (int i = 0; i < polygon.Count; i++)
            {
                float3 start = polygon[i];
                float3 end = polygon[(i + 1) % polygon.Count];
                float distance = math.distance(start, end);
                int segments = Mathf.Max(1, Mathf.CeilToInt(distance / subdivLength));

                // Add start point (end point wird vom nächsten Segment hinzugefügt)
                m_SubdivisionCache.Add(start);

                // Add intermediate points
                for (int s = 1; s < segments; s++)
                {
                    float t = (float)s / segments;
                    m_SubdivisionCache.Add(math.lerp(start, end, t));
                }
            }

            int vertexCount = m_SubdivisionCache.Count;
            if (vertexCount < 3) return true;

            // === STEP 2: Add vertices with terrain height ===
            int baseIndex = outputVertices.Count;

            for (int i = 0; i < vertexCount; i++)
            {
                float3 point = m_SubdivisionCache[i];
                float height = SampleTerrainHeight(point);
                outputVertices.Add(new Vector3(point.x, height, point.z));
                outputColors.Add(color);
            }

            // === STEP 3: Ear Clipping (2D auf XZ-Ebene) ===
            m_EarClipIndices.Clear();
            for (int i = 0; i < vertexCount; i++)
            {
                m_EarClipIndices.Add(i);
            }

            // Winding order prüfen (muss CCW sein für korrektes Ear-Clipping)
            float signedArea = 0f;
            for (int i = 0; i < vertexCount; i++)
            {
                float3 current = m_SubdivisionCache[i];
                float3 next = m_SubdivisionCache[(i + 1) % vertexCount];
                signedArea += (next.x - current.x) * (next.z + current.z);
            }
            bool isCCW = signedArea < 0;
            if (!isCCW)
            {
                m_EarClipIndices.Reverse();
            }

            // V401.87: Collect triangles first, then subdivide
            m_PendingTriangles.Clear();
            m_FinalTriangles.Clear();

            // Ear-Clipping Loop — sammelt Dreiecke in m_PendingTriangles
            while (m_EarClipIndices.Count > 3)
            {
                bool earFound = false;

                for (int i = 0; i < m_EarClipIndices.Count; i++)
                {
                    int prevIdx = (i - 1 + m_EarClipIndices.Count) % m_EarClipIndices.Count;
                    int nextIdx = (i + 1) % m_EarClipIndices.Count;

                    int prev = m_EarClipIndices[prevIdx];
                    int curr = m_EarClipIndices[i];
                    int next = m_EarClipIndices[nextIdx];

                    float2 pPrev = new float2(m_SubdivisionCache[prev].x, m_SubdivisionCache[prev].z);
                    float2 pCurr = new float2(m_SubdivisionCache[curr].x, m_SubdivisionCache[curr].z);
                    float2 pNext = new float2(m_SubdivisionCache[next].x, m_SubdivisionCache[next].z);

                    // Ist dieser Vertex konvex? (CCW cross product > 0)
                    float cross = (pCurr.x - pPrev.x) * (pNext.y - pPrev.y) - (pCurr.y - pPrev.y) * (pNext.x - pPrev.x);
                    if (cross <= 0) continue; // Reflex → kein Ear

                    // Enthält das Dreieck andere Vertices?
                    bool containsOther = false;
                    for (int j = 0; j < m_EarClipIndices.Count; j++)
                    {
                        if (j == prevIdx || j == i || j == nextIdx) continue;
                        int testIdx = m_EarClipIndices[j];
                        float2 pTest = new float2(m_SubdivisionCache[testIdx].x, m_SubdivisionCache[testIdx].z);
                        if (IsPointInTriangle2D(pTest, pPrev, pCurr, pNext))
                        {
                            containsOther = true;
                            break;
                        }
                    }

                    if (!containsOther)
                    {
                        // V401.87: Sammle Dreieck mit depth=0
                        m_PendingTriangles.Add(prev);
                        m_PendingTriangles.Add(curr);
                        m_PendingTriangles.Add(next);
                        m_PendingTriangles.Add(0);  // depth

                        m_EarClipIndices.RemoveAt(i);
                        earFound = true;
                        break;
                    }
                }

                if (!earFound) break;
            }

            // Letztes Dreieck
            if (m_EarClipIndices.Count == 3)
            {
                m_PendingTriangles.Add(m_EarClipIndices[0]);
                m_PendingTriangles.Add(m_EarClipIndices[1]);
                m_PendingTriangles.Add(m_EarClipIndices[2]);
                m_PendingTriangles.Add(0);  // depth
            }

            // === STEP 4: Subdivide triangles for terrain conformity ===
            // V402.4.1: baseIndex für mögliche Fortsetzung speichern
            m_SubdivisionBaseIndex = baseIndex;

            // V402.4: Inkrementelle Subdivision
            bool subdivisionComplete = SubdivideTrianglesForTerrain(outputVertices, outputColors, color, baseIndex, isPreview);

            if (subdivisionComplete)
            {
                // === STEP 5: Output final triangles ===
                for (int i = 0; i < m_FinalTriangles.Count; i++)
                {
                    outputIndices.Add(m_FinalTriangles[i]);
                }
            }

            return subdivisionComplete;
        }

        /// <summary>
        /// V401.86: Check if point P is inside triangle ABC (2D, XZ plane).
        /// Uses barycentric coordinates. Points exactly on edges are excluded.
        /// </summary>
        private static bool IsPointInTriangle2D(float2 p, float2 a, float2 b, float2 c)
        {
            float2 v0 = c - a;
            float2 v1 = b - a;
            float2 v2 = p - a;

            float dot00 = math.dot(v0, v0);
            float dot01 = math.dot(v0, v1);
            float dot02 = math.dot(v0, v2);
            float dot11 = math.dot(v1, v1);
            float dot12 = math.dot(v1, v2);

            float denom = dot00 * dot11 - dot01 * dot01;
            if (math.abs(denom) < 1e-10f) return false;

            float invDenom = 1f / denom;
            float u = (dot11 * dot02 - dot01 * dot12) * invDenom;
            float v = (dot00 * dot12 - dot01 * dot02) * invDenom;

            return (u > 0) && (v > 0) && (u + v < 1);
        }

        /// <summary>
        /// V402.4: Inkrementelle Triangle-Subdivision — verteilt auf mehrere Frames.
        /// Gibt true zurück wenn fertig, false wenn noch in Progress.
        /// </summary>
        private bool SubdivideTrianglesForTerrain(
            List<Vector3> outputVertices,
            List<Color> outputColors,
            Color color,
            int baseIndex,
            bool isPreview)
        {
            float threshold = isPreview ? TRIANGLE_SUBDIVISION_THRESHOLD * 2f : TRIANGLE_SUBDIVISION_THRESHOLD;
            int maxDepth = isPreview ? 2 : MAX_SUBDIVISION_DEPTH;
            float heightThreshold = isPreview ? HEIGHT_DIFF_THRESHOLD * 2f : HEIGHT_DIFF_THRESHOLD;

            // V402.4: Preview ist IMMER synchron — kein State-Sharing mit inkrementeller Tessellation
            if (isPreview)
            {
                m_MidpointCache.Clear();
                m_SubdivisionProcessIndex = 0;
                m_SubdivisionTriangleCount = 0;
            }
            else if (!m_SubdivisionInProgress)
            {
                // Erste Initialisierung für inkrementelle Subdivision
                m_MidpointCache.Clear();
                m_SubdivisionProcessIndex = 0;
                m_SubdivisionTriangleCount = 0;
                m_SubdivisionInProgress = true;
            }

            int iterationsThisFrame = 0;

            while (m_SubdivisionProcessIndex < m_PendingTriangles.Count)
            {
                // V402.4: Lastverteilung — max Iterationen pro Frame (nur für Zone-Meshes, nicht Preview!)
                if (!isPreview && iterationsThisFrame >= SUBDIVISION_ITERATIONS_PER_FRAME)
                {
                    return false;  // Nächsten Frame weitermachen
                }
                iterationsThisFrame++;

                // Safety check
                if (m_SubdivisionTriangleCount >= MAX_TRIANGLES_PER_ZONE)
                {
                    // Max erreicht — Rest direkt ausgeben
                    while (m_SubdivisionProcessIndex < m_PendingTriangles.Count)
                    {
                        int i0 = m_PendingTriangles[m_SubdivisionProcessIndex];
                        int i1 = m_PendingTriangles[m_SubdivisionProcessIndex + 1];
                        int i2 = m_PendingTriangles[m_SubdivisionProcessIndex + 2];

                        m_FinalTriangles.Add(baseIndex + i0);
                        m_FinalTriangles.Add(baseIndex + i1);
                        m_FinalTriangles.Add(baseIndex + i2);
                        m_SubdivisionTriangleCount++;
                        m_SubdivisionProcessIndex += 4;
                    }
                    break;
                }

                int idx0 = m_PendingTriangles[m_SubdivisionProcessIndex];
                int idx1 = m_PendingTriangles[m_SubdivisionProcessIndex + 1];
                int idx2 = m_PendingTriangles[m_SubdivisionProcessIndex + 2];
                int depth = m_PendingTriangles[m_SubdivisionProcessIndex + 3];
                m_SubdivisionProcessIndex += 4;

                Vector3 v0 = outputVertices[baseIndex + idx0];
                Vector3 v1 = outputVertices[baseIndex + idx1];
                Vector3 v2 = outputVertices[baseIndex + idx2];

                // Kantenlängen auf XZ-Ebene
                float len01 = Mathf.Sqrt((v1.x - v0.x) * (v1.x - v0.x) + (v1.z - v0.z) * (v1.z - v0.z));
                float len12 = Mathf.Sqrt((v2.x - v1.x) * (v2.x - v1.x) + (v2.z - v1.z) * (v2.z - v1.z));
                float len20 = Mathf.Sqrt((v0.x - v2.x) * (v0.x - v2.x) + (v0.z - v2.z) * (v0.z - v2.z));
                float maxLen = Mathf.Max(len01, Mathf.Max(len12, len20));

                // Höhendifferenz Check
                float heightDiff = Mathf.Max(
                    Mathf.Abs(v0.y - v1.y),
                    Mathf.Max(Mathf.Abs(v1.y - v2.y), Mathf.Abs(v2.y - v0.y))
                );
                bool needsHeightSubdivision = heightDiff > heightThreshold;

                // Subdivision wenn: XZ zu groß ODER Höhendifferenz zu groß
                if ((maxLen <= threshold && !needsHeightSubdivision) || depth >= maxDepth)
                {
                    m_FinalTriangles.Add(baseIndex + idx0);
                    m_FinalTriangles.Add(baseIndex + idx1);
                    m_FinalTriangles.Add(baseIndex + idx2);
                    m_SubdivisionTriangleCount++;
                }
                else
                {
                    // 1-to-4 Midpoint Subdivision
                    int m01 = GetOrCreateMidpoint(idx0, idx1, v0, v1, outputVertices, outputColors, color, baseIndex);
                    int m12 = GetOrCreateMidpoint(idx1, idx2, v1, v2, outputVertices, outputColors, color, baseIndex);
                    int m20 = GetOrCreateMidpoint(idx2, idx0, v2, v0, outputVertices, outputColors, color, baseIndex);

                    int newDepth = depth + 1;

                    m_PendingTriangles.Add(idx0); m_PendingTriangles.Add(m01); m_PendingTriangles.Add(m20); m_PendingTriangles.Add(newDepth);
                    m_PendingTriangles.Add(m01); m_PendingTriangles.Add(idx1); m_PendingTriangles.Add(m12); m_PendingTriangles.Add(newDepth);
                    m_PendingTriangles.Add(m20); m_PendingTriangles.Add(m12); m_PendingTriangles.Add(idx2); m_PendingTriangles.Add(newDepth);
                    m_PendingTriangles.Add(m01); m_PendingTriangles.Add(m12); m_PendingTriangles.Add(m20); m_PendingTriangles.Add(newDepth);
                }
            }

            // V402.4: Fertig — State zurücksetzen (nur für nicht-Preview)
            if (!isPreview)
            {
                m_SubdivisionInProgress = false;
                m_SubdivisionProcessIndex = 0;
            }
            return true;
        }

        /// <summary>
        /// V401.87: Gets or creates a midpoint vertex for an edge.
        /// Uses cache to avoid duplicate vertices for shared edges.
        /// The midpoint height is sampled from terrain!
        /// </summary>
        private int GetOrCreateMidpoint(
            int idx0, int idx1,
            Vector3 v0, Vector3 v1,
            List<Vector3> outputVertices,
            List<Color> outputColors,
            Color color,
            int baseIndex)
        {
            int minIdx = Mathf.Min(idx0, idx1);
            int maxIdx = Mathf.Max(idx0, idx1);
            long edgeKey = ((long)minIdx << 32) | (uint)maxIdx;

            if (m_MidpointCache.TryGetValue(edgeKey, out int cachedIdx))
            {
                return cachedIdx;
            }

            float midX = (v0.x + v1.x) * 0.5f;
            float midZ = (v0.z + v1.z) * 0.5f;

            // WICHTIG: Terrain-Höhe samplen, NICHT interpolieren!
            float midY = SampleTerrainHeight(new float3(midX, 0, midZ));

            int newIdx = outputVertices.Count - baseIndex;
            outputVertices.Add(new Vector3(midX, midY, midZ));
            outputColors.Add(color);

            m_MidpointCache[edgeKey] = newIdx;

            return newIdx;
        }

        // V402.6: RebuildExistingZonesMeshIfDirty, InvalidateExistingZones entfernt
        // (Depot-Zone-Fill nutzt jetzt OverlayRenderSystem Streifen statt Tessellation-Meshes)

        // V402.6: TessellateZonesIncremental, IsTessellationInProgress, StartIncrementalTessellation,
        // ResetSubdivisionState, UpdateZoneFadeIn entfernt
        // (Depot-Zone-Fill nutzt jetzt OverlayRenderSystem Streifen)

        // V402.6: ComputeGeometryHash, ColorEquals, RebuildSingleZoneMesh, UpdateZoneMeshColors,
        // CombineAllZoneMeshes, RebuildExistingZonesMeshIfDirty (beide Overloads), DrawExistingZonesMesh entfernt

        public unsafe void AddIcon(Vector3 position, Icon type)
        {
            var icon = new NotificationIconBufferSystem.InstanceData
            {
                m_Position = position,
                m_Icon = (float)type,
                m_Params = new float4(2f, 0f, 1f, 1f),
                m_Distance = 10000,
            };
            m_IconInstanceData.Add(icon);
            m_IconBounds.Encapsulate(position);
            if (m_IconInstanceData.Count >= m_IconComputeBuffer.count)
            {
                m_IconComputeBuffer.Release();
                m_IconComputeBuffer = new ComputeBuffer(m_IconInstanceData.Count * 2, sizeof(NotificationIconBufferSystem.InstanceData), ComputeBufferType.Default, ComputeBufferMode.Dynamic);
            }
            InvalidateBuffer();
        }

        public void ClearIconList()
        {
            m_IconInstanceData.Clear();
            m_IconBounds.SetMinMax(Vector3.positiveInfinity, Vector3.negativeInfinity);
        }

        public void InvalidateBuffer()
        {
            m_CameraPosition = Vector3.positiveInfinity;
        }
    }
}
