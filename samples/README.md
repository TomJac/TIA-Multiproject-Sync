# Beispieldaten

Synthetische Exportordner im selben Format, das der Exporter erzeugt (`manifest.json` plus Dateien je CPU).
Sie dienen den automatischen Tests und zum Ausprobieren des Vergleichs ohne TIA Portal.

Die Inhalte sind von Hand nachgebildet und werden durch echte Exporte ersetzt, sobald diese vorliegen.

| Ordner | Gezielte Unterschiede zum Master |
| --- | --- |
| `Master` | Referenz |
| `Anlage_01` | FB_Motor nur Kommentar und Einrückung, DB_Parameter anderer Startwert, FC_Logic anderer Grenzwert, FC_Neu fehlt, FC_Lokal zusätzlich, Variablen mit anderen Adressen |
| `Anlage_02` | Variable M1_Stop fehlt, M1_Run anderer Datentyp, Adressen anders, sonst gleich |
