// ============================================================================
// TTE Farbpalette — Zentrale Quelle fuer alle UI-Farben
// V443.17 (2026-09-01): Erstanlage, Zessons-Direktive "warm, frisch, dezent"
//
// GRUNDSAETZE:
//   1. WARM — kein Teal, kein kaltes Cyan. Jede Farbe hat R >= 50.
//   2. FRISCH — nicht matschig. Saettigung > 30%, nie ausgewaschen.
//   3. DEZENT — nie grell. Keine reinen Primaerfarben (#FF0000 etc.).
//   4. THEMATISCH — jede Farbe hat eine Begruendung, keine Deko-Willkuer.
//   5. ERWEITERBAR — neue Farben einfach anhaengen, Konventionen folgen.
//
// KONVENTION:
//   Jede Farb-Familie hat: base (1.0), light (aufgehellt), dim (gedaempft),
//   bg (Flaechentonung 0.06-0.08), border (uniforme Border 0.18-0.22).
//   bg/border sind fuer die Karten-Toenung (Kompensation fuer Akzent-Borders).
// ============================================================================

// ─────────────────────────────────────────────
// KERN-PALETTE (TTE-Identitaet, unveraenderlich)
// ─────────────────────────────────────────────

/** Werder-Gruen — Feature aktiv, TTE-Signalfarbe. */
export const TTE_GREEN       = 'rgba(34, 197, 94, 1)';     // #22C55E
export const TTE_GREEN_LIGHT = 'rgba(74, 222, 128, 1)';    // #4ADE80
export const TTE_GREEN_DIM   = 'rgba(50, 180, 110, 1)';    // gedeckt, Info-Banner
export const TTE_GREEN_BG    = 'rgba(50, 180, 110, 0.08)';
export const TTE_GREEN_BORDER = 'rgba(50, 180, 110, 0.25)';

/** Amber — Warnung, Monitoring, DynPhase-Kalibrierung. */
export const TTE_AMBER       = 'rgba(245, 158, 11, 1)';    // #F59E0B
export const TTE_AMBER_LIGHT = 'rgba(251, 191, 36, 1)';    // #FBBF24
export const TTE_AMBER_DIM   = 'rgba(217, 140, 30, 1)';
export const TTE_AMBER_BG    = 'rgba(245, 158, 11, 0.07)';
export const TTE_AMBER_BORDER = 'rgba(245, 158, 11, 0.20)';

/** Rot — Fehler, kritisch, Stau, Ampel-Rot. */
export const TTE_RED          = 'rgba(239, 68, 68, 1)';    // #EF4444
export const TTE_RED_LIGHT    = 'rgba(248, 113, 113, 1)';
export const TTE_RED_DIM      = 'rgba(200, 60, 60, 1)';
export const TTE_RED_BG       = 'rgba(239, 68, 68, 0.07)';
export const TTE_RED_BORDER   = 'rgba(239, 68, 68, 0.20)';

// ─────────────────────────────────────────────
// OEFFENTLICHER NAHVERKEHR (OEPNV)
// Warmes Kornblumenblau — Sommerhimmel, nicht Krankenhaus.
// OEPNV ist oeffentlich, zuverlaessig, ruhig = Blau.
// ─────────────────────────────────────────────

export const TRANSIT_BLUE       = 'rgba(100, 152, 220, 1)';   // warmes Mittelblau
export const TRANSIT_BLUE_LIGHT = 'rgba(130, 175, 230, 1)';
export const TRANSIT_BLUE_DIM   = 'rgba(75, 125, 190, 1)';
export const TRANSIT_BLUE_BG    = 'rgba(100, 152, 220, 0.06)';
export const TRANSIT_BLUE_BORDER = 'rgba(100, 152, 220, 0.18)';

// ─────────────────────────────────────────────
// INDIVIDUALVERKEHR (IV)
// Warmes Kupfer-Gold — Strasse, Metall, edel.
// Deutlich verschieden von Amber (heller, goldener vs. Ambers Orange-Stich).
// ─────────────────────────────────────────────

export const IV_COPPER       = 'rgba(205, 158, 88, 1)';    // Kupfer-Gold
export const IV_COPPER_LIGHT = 'rgba(225, 182, 115, 1)';
export const IV_COPPER_DIM   = 'rgba(175, 135, 70, 1)';
export const IV_COPPER_BG    = 'rgba(205, 158, 88, 0.06)';
export const IV_COPPER_BORDER = 'rgba(205, 158, 88, 0.18)';

// ─────────────────────────────────────────────
// FAHRZEUG-KATEGORIEN
// Jede Farbe thematisch begruendet, warm, frisch, dezent.
// ─────────────────────────────────────────────

/** PKW — kuehles Stahlblau (Auto-Metallic, Asphalt-Reflex). */
export const CAR_BLUE        = 'rgba(110, 160, 215, 1)';
export const CAR_BLUE_DIM    = 'rgba(85, 135, 190, 1)';

/** LKW — warmes Logistik-Orange (Container, Transport). */
export const TRUCK_ORANGE       = 'rgba(225, 155, 70, 1)';
export const TRUCK_ORANGE_DIM   = 'rgba(195, 130, 55, 1)';

/** Taxi — Safrangelb (klassisches Taxi weltweit). */
export const TAXI_SAFFRON       = 'rgba(218, 192, 78, 1)';
export const TAXI_SAFFRON_DIM   = 'rgba(190, 165, 60, 1)';

/** Service/Behoerden — warmes Lavendel (behoerdlich, vertrauenswuerdig). */
export const SERVICE_LAVENDER      = 'rgba(150, 128, 195, 1)';
export const SERVICE_LAVENDER_DIM  = 'rgba(125, 105, 170, 1)';

/** Passagiere/Personen — warmes Salbei-Gruen (Mensch = lebendig). */
export const PAX_SAGE         = 'rgba(105, 190, 135, 1)';
export const PAX_SAGE_DIM     = 'rgba(80, 165, 110, 1)';

/** Cargo/Fracht — Terrakotta (Material, Container, Erde). Ersetzt Pink. */
export const CARGO_TERRA       = 'rgba(200, 135, 85, 1)';
export const CARGO_TERRA_DIM   = 'rgba(175, 115, 70, 1)';

/** Fahrrad — frisches Grasgruen (oekologisch, Bewegung). */
export const BIKE_GREEN        = 'rgba(90, 190, 108, 1)';
export const BIKE_GREEN_DIM    = 'rgba(70, 165, 88, 1)';

/** Geparkt — gedaempftes Grau (inaktiv, ruhend). */
export const PARKED_GRAY       = 'rgba(90, 90, 106, 1)';

// ─────────────────────────────────────────────
// LKW SPLIT (Import/Export/Intern)
// Eigene Toene, alle warm, gut unterscheidbar im Stacked-Bar.
// ─────────────────────────────────────────────

/** Import — warmes Ozeanblau (kommt von aussen = Horizont). */
export const IMPORT_BLUE      = 'rgba(95, 150, 200, 1)';

/** Export — warmes Pflaume (geht nach aussen = Ferne). */
export const EXPORT_PLUM      = 'rgba(160, 115, 180, 1)';

/** Intern — Logistik-Orange, gleich wie LKW-Hauptfarbe. */
export const INTERN_ORANGE    = 'rgba(225, 155, 70, 1)';

// ─────────────────────────────────────────────
// SERVICE-FAHRZEUGE (semantische Farben)
// Diese orientieren sich an realen Fahrzeug-Farben.
// Behutsam modernisiert: nicht grell, aber erkennbar.
// ─────────────────────────────────────────────

export const SVC_AMBULANCE  = 'rgba(225, 80, 80, 1)';     // Rettungs-Rot (weicher)
export const SVC_POLICE     = 'rgba(80, 135, 220, 1)';    // Polizei-Blau (waermer)
export const SVC_FIRE       = 'rgba(235, 150, 45, 1)';    // Feuerwehr-Orange
export const SVC_GARBAGE    = 'rgba(80, 180, 115, 1)';    // Muellabfuhr-Gruen (waermer)
export const SVC_MAINTENANCE = 'rgba(155, 120, 200, 1)';  // Wartung-Lila (waermer)
export const SVC_POST       = 'rgba(230, 165, 50, 1)';    // Post-Gelb/Orange
export const SVC_HEARSE     = 'rgba(145, 150, 162, 1)';   // Bestatter-Grau (waermer)

// ─────────────────────────────────────────────
// CHART + UI GRUNDTOENE
// ─────────────────────────────────────────────

/** Chart-Raster, Trennlinien. */
export const GRID_LINE       = 'rgba(255, 255, 255, 0.10)';

/** Positiver Trend. */
export const TREND_UP        = 'rgba(74, 222, 128, 1)';   // = TTE_GREEN_LIGHT

/** Negativer Trend. */
export const TREND_DOWN      = 'rgba(239, 68, 68, 1)';    // = TTE_RED

/** Neutraler Trend. */
export const TREND_NEUTRAL   = 'rgba(160, 165, 175, 1)';

/** Deaktiviert / Dummy / "BALD". */
export const DISABLED_GRAY   = 'rgba(130, 135, 145, 1)';

/** Text-Abstufungen (Fallback wenn CS2-Vars nicht greifen). */
export const TEXT_PRIMARY     = 'rgba(255, 255, 255, 0.92)';
export const TEXT_SECONDARY   = 'rgba(255, 255, 255, 0.60)';
export const TEXT_TERTIARY    = 'rgba(255, 255, 255, 0.38)';

// ─────────────────────────────────────────────
// KARTEN-GRUNDTOENE (fuer Variante C)
// ─────────────────────────────────────────────

/** Standard-Kartenhintergrund. */
export const CARD_BG          = 'rgba(0, 0, 0, 0.20)';

/** Standard-Kartenrand (uniform, alle 4 Seiten). */
export const CARD_BORDER      = 'rgba(255, 255, 255, 0.08)';

/** Sub-Element (IconBox, innere Kachel). */
export const CARD_INSET       = 'rgba(0, 0, 0, 0.25)';

// ─────────────────────────────────────────────
// MONITORING-PALETTE (Leitzentrale V442.68 Nachfolger)
// Amber bleibt fuer passive Monitoring-Elemente.
// Statt Teal: Kornblumen-Blau fuer aktive/interaktive Elemente.
// ─────────────────────────────────────────────

export const OPS_MONITOR      = TTE_AMBER;         // passiv/anzeige
export const OPS_MONITOR_LIGHT = TTE_AMBER_LIGHT;
export const OPS_MONITOR_BG   = TTE_AMBER_BG;

export const OPS_INTERACT     = TRANSIT_BLUE;       // aktiv/interaktion
export const OPS_INTERACT_LIGHT = TRANSIT_BLUE_LIGHT;
export const OPS_INTERACT_BG  = TRANSIT_BLUE_BG;
