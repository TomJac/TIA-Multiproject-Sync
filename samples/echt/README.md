# Echte Exporte (TIA Portal V20)

- `Master`: echter Export eines Testprojekts mit dem Exporter V20 (18.12.2026), unverändert.
- `Anlage_Kopie`: Kopie davon mit gezielten Änderungen, von Hand eingebaut:
  - `FB_Motor.scl`: Startwert `feedbackTime` T#2S → T#3S (abweichend)
  - `FC_ScaleAnalog.scl`: Kommentar ergänzt (kosmetisch)
  - alle `.xml`: anderer Exportzeitpunkt in `DocumentInfo` (muss ignoriert werden)
- `L1`: echter Export einer in TIA geänderten Projektkopie (18.12.2026): Variable `abc` in DB_Parameter,
  neuer PLC-Datentyp `a`, FC_CountBits inkonsistent (Übersetzungsfehler, daher nicht exportierbar).
