// V428.0 (RIBBON, Stufe 1): Eigenes Mesh-Rendering fuer die Flow-Rivers-Bandkoerper.
// ARCHITEKTUR-ENTSCHEID (workspace/2026-07-14/V428_Ribbon_Folgefehler_Analyse.md, Zessons-GO):
// Die OverlayRenderSystem-Strich-Grammatik kann strukturell keine Taper/Farbverlaeufe/
// verschmelzenden Zusammenfluesse (4x NEIN am Decomp belegt) — der Band-KOERPER wandert
// deshalb in ein Triangle-Strip-Mesh mit Per-Vertex-Breite/Farbe/Alpha. Muster 1:1 aus dem
// produktiven Systems/Overlay/RenderSystem.cs (beginContextRendering-Hook, Graphics.DrawMesh,
// Shader-Fallback-Chain, UInt32-Indices, MarkDynamic) — BEWUSST eine EIGENE Instanz: die
// Tool-RenderSystem-Buffers gehoeren dem Lane-Editor-Workflow (E1, Folgefehler-Analyse).
// Dieses System haelt NUR Mesh + Material + Sichtbarkeits-Flag; die Geometrie baut der
// RibbonBuildJob in FlowRiversSystem (Burst, gated) und laedt sie hier per Upload() hoch.
using System.Collections.Generic;
using Game;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace C2VM.TrafficToolEssentials.Systems.FlowRivers;

public partial class FlowRibbonRenderSystem : GameSystemBase
{
    private Mesh m_Mesh;
    private Material m_Material;
    private MaterialPropertyBlock m_Block;
    private bool m_Visible;    // von FlowRiversSystem pro Frame gesetzt (Nahzoom-Gate + Enabled)
    private bool m_HasContent; // Upload() setzt; leeres Mesh wird nie submitted
    // V429.1 (Boote ins Mesh): eigener Puls-Kanal — zweites Mesh + zweites Material mit
    // renderQueue+1, damit die Kometen DETERMINISTISCH ueber dem Bandkoerper liegen
    // (gleiche Transparent-Queue wuerde sonst distanzsortiert-zufaellig stapeln).
    private Mesh m_PulseMesh;
    private Material m_PulseMaterial;
    private bool m_PulseHasContent;
    // V441.4 (STRICH-AERA-AUDIT, Sicherheitsnetz): Einmal-Warnung fuer nicht-endliche Bounds
    // (s. Upload) — ohne Flag wuerde der Puls-Pfad die Meldung jeden Frame spammen.
    // V441.8: ClearMesh() setzt die Flags zurueck (Overlay-Off/Load) — neue Stadt/neuer Toggle-
    // Zyklus bekommt wieder EINE Diagnose-Chance; Frame-Spam bleibt strukturell ausgeschlossen.
    // V441.12 (Preflight P1-Fund): getrennte Flags je Kanal — ein geteiltes Flag liess die
    // zuerst feuernde Warnung (z.B. Puls, laeuft jeden Frame) die des anderen Kanals maskieren.
    private bool m_WarnedNanBoundsBody;
    private bool m_WarnedNanBoundsPulse;
    // V441.29c (Audit-Fund F-5): dasselbe Muster fuer den Farb-/Vertex-Laengen-Mismatch. Getrennte
    // Flags je Kanal aus exakt dem V441.12-Grund (s. Kommentar oben) — der Puls-Kanal laeuft jeden
    // Frame und wuerde die Ribbon-Warnung sonst maskieren.
    private bool m_WarnedColorMismatchBody;
    private bool m_WarnedColorMismatchPulse;
    // V442.37 (Polish P9, GPU-BUFFER-KAPAZITAET): SetVertexBufferParams/SetIndexBufferParams legen die GPU-Buffer
    // bei JEDER Aenderung der Zahl neu an. Der Puls-Kanal laedt jeden Frame mit schwankender Vertexzahl (Boote
    // an/aus, GW-Raster, Hotspot-Scheiben) => Reallokation pro Frame; der Body-Kanal bei jedem Rebuild. Jetzt
    // werden die Params nur gesetzt, wenn der Bedarf die gehaltene Kapazitaet uebersteigt (mit 25 % Reserve);
    // die SubMesh beschreibt weiterhin exakt die GENUTZTEN Indizes, ueberzaehlige Buffer-Eintraege werden nie
    // referenziert (Indizes < genutzte Vertexzahl, Topologie-Beweis V441.23c), Bounds kommen ohnehin aus dem Job.
    // Clear(false) im Leerfall gibt die Buffer frei => Kapazitaeten auf 0 (sonst schriebe der naechste Upload in
    // freigegebene Buffer). Kennzahl: UploadRibbon/UploadPulseMax im Perf-Log (vorher bis 6,7 / 5,1 ms).
    private int m_BodyVertCap, m_BodyIndexCap;
    private int m_PulseVertCap, m_PulseIndexCap;
    private const float k_CapGrow = 1.25f;
    // V442.39 (Production-Netz, Fehler-ISOLATION an der Grenze zur Mesh-API): Wirft die Unity-Mesh-API im Upload
    // (Treiber-/Engine-Fehler, keine bekannte Ursache — die eigenen Guards stehen davor), bliebe die Kette im
    // Aufrufer "dirty" und der Upload wuerde JEDEN Frame erneut werfen (ComponentSystemGroup faengt und loggt je
    // System-Update: Log-Spam, Feature haengt). Hier: Einmal-Fehler-Log MIT Exception (nichts wird versteckt),
    // Mesh leeren, Kapazitaeten zurueck, HasContent=false => der Overlay-Fallback uebernimmt sichtbar (Loch-
    // Verbot), der Aufrufer schliesst seinen Rebuild normal ab. Der Latch SPERRT den Kanal danach (kein erneuter
    // Versuch je Frame — eine gefangene Mono-Exception kostet Stacktrace + GC, im Puls-Kanal waere das jeden
    // Frame); Reset in ClearMesh = Feature-Toggle/Load als bewusster Neuversuch. Im Normalfall unveraendertes
    // Verhalten.
    private bool m_UploadFailedBody, m_UploadFailedPulse;
    // V441.27 (PERF): Vertex-Layout fuer die Advanced Mesh API. ZWEI Streams, weil Positionen
    // und Farben aus getrennten NativeArrays kommen (der Burst-Job fuellt sie parallel) — so
    // wandert jeder Block ohne Umkopieren in seinen GPU-Buffer. Format wie bisher: float3
    // Position, Color32 als UNorm8x4. UVs setzen wir wie zuvor nicht; Sprites/Default kommt
    // damit aus (seit V428.0 produktiv belegt).
    private static readonly VertexAttributeDescriptor[] k_VertexLayout =
    {
        new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
        new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4, 1),
    };
    // Alle drei Flags sind einzeln begruendet (s. Upload) — keine pauschale "schneller"-Wahl.
    private const MeshUpdateFlags k_UploadFlags =
        MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontNotifyMeshUsers;

    protected override void OnCreate()
    {
        base.OnCreate();
        m_Block = new MaterialPropertyBlock();
        m_Mesh = new Mesh();
        m_Mesh.hideFlags = HideFlags.HideAndDontSave;
        m_Mesh.indexFormat = IndexFormat.UInt32; // >65k Vertices moeglich (Muster RenderSystem.cs:119)
        m_Mesh.MarkDynamic();
        // Shader-Fallback-Chain — produktiv erprobt (RenderSystem.cs:122-141, V400.81)
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null)
            shader = Shader.Find("UI/Default");
        if (shader == null)
            shader = Shader.Find("Hidden/InternalColored");
        if (shader == null)
        {
            shader = Shader.Find("Coherent/ViewShader");
            Mod.LogWarn("[FlowRibbon] Transparent shader not found, using Coherent/ViewShader (no alpha support)");
        }
        if (shader == null)
            Mod.LogError("[FlowRibbon] No shader found! Ribbon will not render.");
        m_Material = shader != null ? new Material(shader) : null;
        // V429.1: Puls-Kanal (Mesh wird JEDEN Frame neu befuellt -> MarkDynamic zwingend)
        m_PulseMesh = new Mesh();
        m_PulseMesh.hideFlags = HideFlags.HideAndDontSave;
        m_PulseMesh.indexFormat = IndexFormat.UInt32;
        m_PulseMesh.MarkDynamic();
        m_PulseMaterial = shader != null ? new Material(shader) : null;
        if (m_PulseMaterial != null)
            m_PulseMaterial.renderQueue = m_PulseMaterial.renderQueue + 1; // Kometen UEBER dem Koerper
        RenderPipelineManager.beginContextRendering += Render;
        Enabled = false; // kein OnUpdate noetig — rein Hook-getrieben; Upload/Visible kommen von aussen
        Mod.LogDebug("[FlowRibbon] Created");
    }

    protected override void OnDestroy()
    {
        RenderPipelineManager.beginContextRendering -= Render;
        if (m_Mesh != null) Object.Destroy(m_Mesh);
        if (m_Material != null) Object.Destroy(m_Material);
        if (m_PulseMesh != null) Object.Destroy(m_PulseMesh);         // V429.1
        if (m_PulseMaterial != null) Object.Destroy(m_PulseMaterial); // V429.1
        base.OnDestroy();
    }

    protected override void OnUpdate()
    {
        // leer — Zeichnung laeuft ueber den Pipeline-Hook (Muster RenderSystem.cs:236-238),
        // Daten kommen per Upload() aus FlowRiversSystem.
    }

    private void Render(ScriptableRenderContext context, List<Camera> cameras)
    {
        // V442.24-Review [STALE V429.2b-INVARIANTE]: Das Puls-Mesh hing am BODY-Gate
        // (m_HasContent) — Begruendung damals: "Kometen ohne Bandkoerper darunter waeren
        // ohnehin ein Anzeigefehler". Seit der V442.23-LOD-ENTKOPPLUNG stimmt das nicht
        // mehr: Der PulseBuildJob emittiert Hotspot-WOLKEN auch ohne Boote/Bandkoerper.
        // Mit dem alten Gate waere im Randfall "Body leer, Hotspots vorhanden" die Wolke
        // UNSICHTBAR — und zwar OHNE Overlay-Fallback, denn m_PulseMeshActive (DrawJob)
        // fragt PulseHasContent, nicht die tatsaechliche Submission: der Fallback bliebe
        // gleichzeitig unterdrueckt (fehlerfrei-unsichtbar-Klasse, Fall-29-Verwandtschaft).
        // Jetzt zeichnet jeder Kanal an seinem EIGENEN Content-Gate; m_Visible bleibt das
        // gemeinsame Feature-Gate. Boote ohne Bandkoerper kann es weiterhin nicht geben
        // (gleicher Cache: Body leer => keine Baender => keine Boote — nur Hotspots).
        if (!m_Visible || m_Material == null)
            return;
        if (!m_HasContent && !m_PulseHasContent)
            return;
        foreach (Camera camera in cameras)
        {
            // CameraType.Game-Filter wie im Muster (F14: Reflexions-/Sonderkameras aussen vor)
            if (camera.cameraType == CameraType.Game)
            {
                if (m_HasContent)
                    Graphics.DrawMesh(m_Mesh, Matrix4x4.identity, m_Material, 0, camera, 0, m_Block,
                        castShadows: false, receiveShadows: false);
                // V429.1: Kometen-Mesh (Queue+1 -> liegt garantiert ueber dem Koerper)
                if (m_PulseHasContent && m_PulseMaterial != null)
                    Graphics.DrawMesh(m_PulseMesh, Matrix4x4.identity, m_PulseMaterial, 0, camera, 0, m_Block,
                        castShadows: false, receiveShadows: false);
            }
        }
    }

    // Wird von FlowRiversSystem nach abgeschlossenem RibbonBuildJob aufgerufen (Main-Thread,
    // Handle bereits completed — Aufrufer garantiert Job-Safety). Rueckgabe: Vertex-Zahl
    // (fuer die Stats-Zeile). calculateBounds:false + Job-AABB via mesh.bounds (V440.2; F9 —
    // identity-Matrix braucht korrekte Mesh-Bounds, sonst cullt die Kamera das Mesh falsch;
    // der V441.4-Guard unten haelt nicht-endliche Bounds aus genau diesem Culling heraus).
    public int Upload(NativeArray<float3> vertices, NativeArray<int> indices, NativeArray<Color32> colors, float3 bbMin, float3 bbMax)
    {
        // V441.27: Clear NUR noch im Leer-Fall. Bei Inhalt definieren SetVertexBufferParams/
        // SetIndexBufferParams/SetSubMesh das Mesh ohnehin vollstaendig neu — ein vorheriges
        // Clear gaebe die Buffer nur frei, damit sie sofort wieder alloziert werden (bei bis zu
        // 72k Vertices kein Rundungsfehler). Fuer den Leer-Fall bleibt es zwingend, sonst
        // stuenden alte Daten im Mesh.
        // V428.0c (Fall-29-Guard, Loch-Verbot): Ohne Material rendert Render() nichts — dann darf
        // HasContent NIE true werden, sonst wuerde der Overlay-Pfad die Bandkoerper ueberspringen
        // und die Stadt waere fehlerfrei-unsichtbar. Material null => Overlay uebernimmt komplett.
        m_HasContent = m_Material != null && vertices.Length >= 3 && indices.Length >= 3 && !m_UploadFailedBody; // V442.39: Kanal nach Upload-Fehler gesperrt
        // V441.4 (STRICH-AERA-AUDIT, letztes Sicherheitsnetz der Fallback-Kette): nicht-endliche
        // AABB = mindestens ein NaN/Inf-Vertex (denkbare Quelle: korrupte Terrain-Heightmap —
        // die TryAddBand-NaN-Ruestung prueft nur die KURVEN, das Terrain-Sample kommt spaeter).
        // Ein NaN-Bounds-Mesh fiele STILL aus dem Kamera-Culling (unsichtbar, kein Fehler, kein
        // Log) — stattdessen HasContent=false: der Overlay-Strich-Notnagel uebernimmt sichtbar
        // (Loch-Verbot) und die Einmal-Warnung nennt die Ursache.
        if (m_HasContent && (!math.all(math.isfinite(bbMin)) || !math.all(math.isfinite(bbMax))))
        {
            m_HasContent = false;
            if (!m_WarnedNanBoundsBody)
            {
                m_WarnedNanBoundsBody = true;
                Mod.LogWarn("[FlowRibbon] Non-finite ribbon bounds (NaN vertex?) — overlay fallback takes over");
            }
        }
        if (m_HasContent)
        {
            try
            {
                // V441.27 (PERF, Zessons-Einwand "0.5-0.7ms bei 11.76ms CPU Main sind nicht
                // gegenstandslos" — er hat recht, das sind 4-6% des Frame-Budgets):
                // Umstellung von SetVertices/SetColors/SetIndices auf die ADVANCED MESH API.
                // Der alte Weg fuehrt pro Aufruf eine Format-Aushandlung und eine INDEX-VALIDIERUNG
                // durch (Unity prueft jeden Index gegen die Vertexzahl — ein voller Durchlauf ueber
                // bis zu ~145k Indizes, jeden Frame im Puls-Kanal). Mit expliziten Buffer-Params
                // und MeshUpdateFlags entfaellt beides; die Daten wandern als roher Block in den
                // GPU-Buffer. Die Flags sind hier ALLE sicher begruendbar:
                //   DontValidateIndices    — die Indizes baut unser eigener Burst-Job aus einem
                //                            geschlossenen Quad-Muster, sie koennen nicht ausserhalb
                //                            der Vertexzahl liegen (Topologie-Beweis V441.23c).
                //   DontRecalculateBounds  — die AABB kommt fertig aus dem Job (V440.2).
                //   DontNotifyMeshUsers    — niemand haengt an Mesh-Change-Callbacks; wir zeichnen
                //                            selbst per Graphics.DrawMesh.
                // V441.28c (STABILITAETS-GUARD, letzte Trace-Runde): colors und vertices werden vom
                // Job parallel gefuellt und sind damit gleich lang — aber SetVertexBufferData schreibt
                // ROH in den nativen Buffer, dessen Groesse aus vertices.Length stammt. Waeren sie je
                // ungleich (kuenftiger Job-Fehler, uebersprungener Add), waere das ein Buffer-Overflow
                // in nativem Code statt einer Managed-Exception wie beim alten SetColors-Weg. Bei
                // ~200k Usern ist ein stiller nativer Crash die teuerste aller Fehlerklassen —
                // deshalb hier geklemmt: kostet einen min()-Aufruf pro Upload, nicht pro Vertex.
                // V441.29c [AUDIT-FUND F-5]: Die Klemmung verhindert den Overflow — aber sie SCHLUCKT
                // einen Mismatch bisher lautlos. Ein zu kurzer Farb-Puffer hinterliesse den Rest des
                // Streams undefiniert (zufaellige Farben statt eines erkennbaren Fehlerbildes), und
                // niemand erfaehre je davon. Direkt darueber liegt bereits ein zweistufiges NaN-Netz
                // mit Einmal-Warnung — dieselbe Behandlung gehoert hierher, sonst ist der eine
                // Fehlerpfad beobachtbar und der andere nicht. Einmal-Flag, weil das pro Frame
                // feuern wuerde und ein zugespamtes Log niemandem hilft.
                int vCount = vertices.Length;
                // Flag PRO KANAL (nicht geteilt): genau das war der V441.12-Preflight-Fund einen
                // Block weiter oben — ein gemeinsames Flag laesst den zuerst feuernden Kanal (Puls,
                // jeden Frame) die Warnung des anderen maskieren.
                if (colors.Length != vCount && !m_WarnedColorMismatchBody)
                {
                    m_WarnedColorMismatchBody = true;
                    Mod.LogWarn($"[FlowRibbon] Ribbon: Farb-/Vertex-Puffer ungleich lang (colors={colors.Length}, verts={vCount})"
                        + " — Farben werden geklemmt, ein Teil des Bandes zeigt undefinierte Farbwerte."
                        + " Ursache liegt stromaufwaerts im Job, nicht im Upload.");
                }
                // V442.37 (P9): Params nur bei Wachstum — s. Feld-Kommentar m_BodyVertCap.
                if (vCount > m_BodyVertCap)
                {
                    m_BodyVertCap = (int)(vCount * k_CapGrow);
                    m_Mesh.SetVertexBufferParams(m_BodyVertCap, k_VertexLayout);
                }
                m_Mesh.SetVertexBufferData(vertices, 0, 0, vCount, 0, k_UploadFlags);
                m_Mesh.SetVertexBufferData(colors, 0, 0, math.min(colors.Length, vCount), 1, k_UploadFlags);
                if (indices.Length > m_BodyIndexCap)
                {
                    m_BodyIndexCap = (int)(indices.Length * k_CapGrow);
                    m_Mesh.SetIndexBufferParams(m_BodyIndexCap, IndexFormat.UInt32);
                }
                m_Mesh.SetIndexBufferData(indices, 0, 0, indices.Length, k_UploadFlags);
                m_Mesh.subMeshCount = 1;
                m_Mesh.SetSubMesh(0, new SubMeshDescriptor(0, indices.Length, MeshTopology.Triangles), k_UploadFlags);
                // V440.2 (P3-mesh-bounds, Richter-akzeptiert): AABB kommt fertig aus dem Burst-Job
                // (dort quasi gratis) — RecalculateBounds iterierte ALLE Verts auf dem Main-Thread
                // (der auf 4-Kern-Zielhardware knappste Thread). Identische Semantik (F9-Culling).
                m_Mesh.bounds = new Bounds((bbMin + bbMax) * 0.5f, bbMax - bbMin);
            }
            catch (System.Exception e) // V442.39: s. Feld-Kommentar m_UploadFailedBody
            {
                if (!m_UploadFailedBody)
                {
                    m_UploadFailedBody = true;
                    Mod.LogError($"[FlowRibbon] Ribbon-Mesh-Upload fehlgeschlagen (verts={vertices.Length}, indices={indices.Length}) — Overlay-Fallback uebernimmt: {e}");
                }
                m_Mesh.Clear(false);
                m_BodyVertCap = 0; m_BodyIndexCap = 0;
                m_HasContent = false;
                return 0;
            }
        }
        else
        {
            m_Mesh.Clear(false); // V441.27: nur hier noetig (s. Kommentar oben)
            m_BodyVertCap = 0; m_BodyIndexCap = 0; // V442.37 (P9): Buffer sind freigegeben
        }
        return vertices.Length;
    }

    public void SetVisible(bool visible)
    {
        m_Visible = visible;
    }

    // V429.1: Puls-Upload — jeden Frame neu (1-Frame-Latenz-Pattern; Aufrufer garantiert
    // completed Handle). Material-null-Guard wie beim Koerper (Fall-29-Klasse).
    public int UploadPulses(NativeArray<float3> vertices, NativeArray<int> indices, NativeArray<Color32> colors, float3 bbMin, float3 bbMax)
    {
        m_PulseHasContent = m_PulseMaterial != null && vertices.Length >= 3 && indices.Length >= 3 && !m_UploadFailedPulse; // V442.39: Kanal nach Upload-Fehler gesperrt
        // V441.4: NaN-Bounds-Netz, Spiegel Upload (s. dort) — Puls-Mesh faellt auf Overlay-Streaks zurueck
        if (m_PulseHasContent && (!math.all(math.isfinite(bbMin)) || !math.all(math.isfinite(bbMax))))
        {
            m_PulseHasContent = false;
            if (!m_WarnedNanBoundsPulse)
            {
                m_WarnedNanBoundsPulse = true;
                Mod.LogWarn("[FlowRibbon] Non-finite pulse bounds (NaN vertex?) — overlay fallback takes over");
            }
        }
        if (m_PulseHasContent)
        {
            try
            {
                // V441.27: Advanced Mesh API (Begruendung s. Upload). HIER zaehlt sie am meisten —
                // dieser Kanal laeuft JEDEN Frame und trug im Test bis zu 72648 Vertices.
                int vCountP = vertices.Length; // V441.28c: Stabilitaets-Guard, s. Upload
                if (vCountP > m_PulseVertCap) // V442.37 (P9): Params nur bei Wachstum — s. Feld-Kommentar m_BodyVertCap
                {
                    m_PulseVertCap = (int)(vCountP * k_CapGrow);
                    m_PulseMesh.SetVertexBufferParams(m_PulseVertCap, k_VertexLayout);
                }
                // V441.29c (F-5): Spiegel der Ribbon-Warnung, eigenes Flag (V441.12-Muster).
                if (colors.Length != vCountP && !m_WarnedColorMismatchPulse)
                {
                    m_WarnedColorMismatchPulse = true;
                    Mod.LogWarn($"[FlowRibbon] Puls: Farb-/Vertex-Puffer ungleich lang (colors={colors.Length}, verts={vCountP})"
                        + " — Farben werden geklemmt, ein Teil der Pulse zeigt undefinierte Farbwerte."
                        + " Ursache liegt stromaufwaerts im Job, nicht im Upload.");
                }
                m_PulseMesh.SetVertexBufferData(vertices, 0, 0, vCountP, 0, k_UploadFlags);
                m_PulseMesh.SetVertexBufferData(colors, 0, 0, math.min(colors.Length, vCountP), 1, k_UploadFlags);
                if (indices.Length > m_PulseIndexCap)
                {
                    m_PulseIndexCap = (int)(indices.Length * k_CapGrow);
                    m_PulseMesh.SetIndexBufferParams(m_PulseIndexCap, IndexFormat.UInt32);
                }
                m_PulseMesh.SetIndexBufferData(indices, 0, 0, indices.Length, k_UploadFlags);
                m_PulseMesh.subMeshCount = 1;
                m_PulseMesh.SetSubMesh(0, new SubMeshDescriptor(0, indices.Length, MeshTopology.Triangles), k_UploadFlags);
                m_PulseMesh.bounds = new Bounds((bbMin + bbMax) * 0.5f, bbMax - bbMin); // V440.2 (P3): Job-AABB statt Main-Thread-Recalculate — JEDEN Frame gespart
            }
            catch (System.Exception e) // V442.39: s. Feld-Kommentar m_UploadFailedPulse
            {
                if (!m_UploadFailedPulse)
                {
                    m_UploadFailedPulse = true;
                    Mod.LogError($"[FlowRibbon] Puls-Mesh-Upload fehlgeschlagen (verts={vertices.Length}, indices={indices.Length}) — Overlay-Fallback uebernimmt: {e}");
                }
                m_PulseMesh.Clear(false);
                m_PulseVertCap = 0; m_PulseIndexCap = 0;
                m_PulseHasContent = false;
                return 0;
            }
        }
        else
        {
            m_PulseMesh.Clear(false); // V441.27: nur hier noetig (s. Upload)
            m_PulseVertCap = 0; m_PulseIndexCap = 0; // V442.37 (P9): Buffer sind freigegeben
        }
        return vertices.Length;
    }

    public void ClearMesh()
    {
        if (m_Mesh != null) m_Mesh.Clear(false);
        if (m_PulseMesh != null) m_PulseMesh.Clear(false); // V429.1
        m_BodyVertCap = 0; m_BodyIndexCap = 0; m_PulseVertCap = 0; m_PulseIndexCap = 0; // V442.37 (P9)
        m_HasContent = false;
        m_PulseHasContent = false;
        m_Visible = false;
        m_WarnedNanBoundsBody = false;  // V441.8: neue Diagnose-Chance pro Toggle-Zyklus/Load (s. Feld-Kommentar)
        m_WarnedNanBoundsPulse = false; // V441.12: je Kanal ein eigenes Flag
        m_WarnedColorMismatchBody = false;  // V441.29c: gleiche Diagnose-Chance wie das NaN-Netz
        m_WarnedColorMismatchPulse = false;
        m_UploadFailedBody = false;         // V442.39: Upload-Fehler-Latch (s. Feld-Kommentar)
        m_UploadFailedPulse = false;
    }

    public bool HasContent => m_HasContent;
    public bool PulseHasContent => m_PulseHasContent; // V429.1
}
