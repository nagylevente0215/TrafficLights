namespace C2VM.TrafficToolEssentials.Systems.DepotZone;

/// <summary>
/// V459.4 (DZA-5): Die reinen Entscheidungsregeln der Depot-Zonen — bewusst OHNE Unity-/Game-Typen, damit der
/// Testkern (workspace/2026-10-14/DZA5_Tests) genau DIESE Datei kompiliert und gegen die Bestands-Praedikate prueft.
///
/// FORMEL-QUELLE (Doktrin "Geteilte Formel-Quellen"): <see cref="IsLineAllowedForDepot"/> ist die EINE Entscheidung
/// "darf ein Fahrzeug dieses Depots diese Linie bedienen?". Sie ist bitgleich zu den beiden Bestands-Praedikaten, die den
/// Depot-ServiceDispatch-Buffer filtern:
///  - Zonen-Depot:      FilterServiceDispatches  (lineRestricted ? lineZone == depotZone : depotOpen),
///  - Nicht-Zonen-Depot: ProtectZoneLines 1A/1B  (eine aktiv beschraenkte Linie ist ein Verstoss).
/// V459.4 wendet sie auf die ZWEITE Dispatch-Strecke an (ServiceDispatch-Buffer der FAHRZEUGE = Vanillas Re-Tasking,
/// DepotZoneRetaskGuardSystem); V459.4.2: der Reconcile-Durchlauf, der sie ebenfalls benutzte, ist entfernt. Wer eines der
/// Praedikate aendert, muss die Regel HIER und an den beiden Bestandsstellen im selben Schritt anpassen.
/// </summary>
internal static class DepotZoneRules
{
    /// <summary>
    /// Darf ein Fahrzeug eines Depots auf einer Linie fahren?
    /// - Zonen-Depot (<paramref name="depotZoneId"/> &gt; 0): aktiv beschraenkte Linie => nur die EIGENE Zone (kein Zone-Stealing,
    ///   auch nicht von offenen Zonen); unbeschraenkte Linie => nur wenn die Zone "fuer nicht zugewiesene Linien" offen ist.
    /// - Nicht-Zonen-Depot (<paramref name="depotZoneId"/> == 0): nur unbeschraenkte Linien.
    /// "Beschraenkt" heisst IsRestrictionActive (Zone &gt; 0 UND Linien-Schalter an), nie "Komponente vorhanden" (DZA-2).
    /// </summary>
    internal static bool IsLineAllowedForDepot(bool lineRestricted, int lineZoneId, int depotZoneId, bool depotOpenForUnrestricted)
    {
        if (depotZoneId > 0)
            return lineRestricted ? lineZoneId == depotZoneId : depotOpenForUnrestricted;

        return !lineRestricted;
    }

    /// <summary>
    /// Nachfuehrung von PublicTransport/CargoTransport.m_RequestCount, wenn ein Eintrag aus dem ServiceDispatch-Buffer eines
    /// FAHRZEUGS entfernt wird. Invariante der Vanilla-Fahrzeug-AI (TransportCarAISystem.CheckServiceDispatches :894-995,
    /// SelectNextDispatch :1038-1160): die ersten m_RequestCount Eintraege sind "angenommen", dahinter liegen frisch von TVDS
    /// angehaengte, noch nicht angenommene Eintraege. Wird ein angenommener Eintrag (Index &lt; Zaehler) entfernt, sinkt der Zaehler um 1;
    /// ein nicht angenommener Eintrag (der Normalfall direkt nach dem TVDS-Dispatch) laesst ihn unveraendert.
    /// </summary>
    internal static int RequestCountAfterRemoval(int requestCount, int removedIndex)
    {
        return removedIndex < requestCount ? requestCount - 1 : requestCount;
    }
}
