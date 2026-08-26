// === V385: TRANSIT OPERATIONS DUAL-COLOR SCHEMA ===
// V442.68: Palette milchig modernisiert (Jens: "milchig statt druckvoll tuerkis").
//   Teal: R von 0 auf 75+ angehoben, Saettigung reduziert (~50% statt 100%).
//   Amber: R/G/B leicht gedeckter (255->240), Grundcharakter bewahrt.
//   Vorbild: GreenWave/Flow-Rivers (rgba(50,180,110,1) = gedeckt, nie R=0).

// AMBER - Fuer Monitoring/Anzeige (passive Elemente)
export const OPS_AMBER = "rgba(240, 168, 60, 1)";
export const OPS_AMBER_LIGHT = "rgba(240, 195, 90, 1)";
export const OPS_AMBER_DARK = "rgba(192, 130, 38, 1)";
export const OPS_AMBER_GLOW = "0 0 12rem rgba(240, 168, 60, 0.4)";
export const OPS_AMBER_BG = "rgba(240, 168, 60, 0.15)";

// TEAL - Fuer Interaktion/Buttons (aktive Elemente)
export const OPS_TEAL = "rgba(75, 180, 175, 1)";
export const OPS_TEAL_LIGHT = "rgba(110, 200, 195, 1)";
export const OPS_TEAL_DARK = "rgba(55, 150, 145, 1)";
export const OPS_TEAL_GLOW = "0 0 12rem rgba(75, 180, 175, 0.4)";
export const OPS_TEAL_BG = "rgba(75, 180, 175, 0.15)";
