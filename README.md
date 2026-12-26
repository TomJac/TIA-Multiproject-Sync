# TIA Multiprojekt Sync

Vergleicht bis zu 20 TIA-Portal-Projekte (V20) mit einem Masterprojekt und markiert die Unterschiede
in Variablentabellen, PLC-Datentypen, Bausteinen und Datenbausteinen. Übernahme aus dem Master,
Übersetzen und Laden folgen in späteren Phasen.

Konzept, offene Punkte und Phasenplan: siehe Konzeptdokument im Projekt.

## Aufbau

| Projekt | Zielplattform | Aufgabe |
| --- | --- | --- |
| `src/TiaSync.Core` | .NET Standard 2.0 | Exportformat (`manifest.json`), Normalisierung, Vergleich, Regelwerk. Braucht kein TIA Portal. |
| `src/TiaSync.Exporter.V20` | .NET Framework 4.8, x64 | Öffnet ein Projekt über TIA Portal Openness V20, übersetzt und exportiert. Nur auf einem Rechner mit TIA Portal V20. |
| `src/TiaSync.Cli` | .NET 8 | Kommandozeile `tiasync`: vergleicht Exportordner und schreibt einen Excel-Bericht. |
| `src/TiaSync.Reporting` | .NET 8 | Excel-Bericht und Suche des Exporters, gemeinsam für Kommandozeile und Oberfläche. |
| `src/TiaSync.App` | .NET 8 (Avalonia) | Oberfläche `TiaSync.exe`: Anlagenliste, Vergleichsmatrix, Übernahme. |
| `tests/TiaSync.Core.Tests` | .NET 8 | Automatische Tests auf den Beispieldaten in `samples/`. |
| `tests/TiaSync.App.Tests` | .NET 8 | Tests der Oberfläche ohne Bildschirm. |

Ablauf: **Exportieren** (je Projekt einmal, mit TIA) → **Vergleichen** (ohne TIA, beliebig oft, schnell).

## Einrichtung mit VS Code (kein Visual Studio nötig)

Alles wird mit der `dotnet`-Kommandozeile gebaut. Einmalig auf dem PG:

1. **.NET SDK 8** installieren: `winget install Microsoft.DotNet.SDK.8` (oder Installer von dot.net).
   Das SDK baut auch den .NET-Framework-4.8-Exporter; die Referenzassemblies kommen automatisch als
   NuGet-Paket. Das *.NET Framework 4.8 Developer Pack* ist nicht zwingend nötig, schadet aber nicht.
   Die .NET-Framework-4.8-Laufzeit ist auf jedem aktuellen Windows vorhanden.
2. **VS Code** mit der Erweiterung **C#** (`ms-dotnettools.csharp`); VS Code schlägt sie beim Öffnen des Ordners vor.
3. **TIA Portal V20** mit der Komponente *TIA Openness*.
4. Windows-Benutzer in die lokale Gruppe **Siemens TIA Openness** aufnehmen, danach ab- und wieder anmelden.

Danach den Ordner in VS Code öffnen:

| Aktion | So geht's |
| --- | --- |
| Bauen | `Strg+Umschalt+B` (Task *build*) |
| Tests | `Strg+Umschalt+P` → *Tasks: Run Test Task* |
| Beispiel-Vergleich ohne TIA | Task *Beispiel-Vergleich* → erzeugt `bericht.xlsx` |
| Projekt exportieren / debuggen | Ausführen und Debuggen (`F5`) → *Exporter V20 (Projekt exportieren)*, fragt nach Projekt und Exportordner |
| Eigene Exporte vergleichen | `F5` → *Vergleich (eigene Exporte)* |

Der Exporter läuft auf dem klassischen .NET Framework; der Debugger der C#-Erweiterung unterstützt das unter
Windows über den Konfigurationstyp `clr` (bereits eingerichtet).

## Bauen im Terminal

Alternativ zu den Tasks, im Terminal von VS Code:

```powershell
git clone https://github.com/TomJac/TIA-Multiproject-Sync.git
cd TIA-Multiproject-Sync
dotnet build TiaSync.sln -c Release
dotnet test tests/TiaSync.Core.Tests
```

TIA an anderem Ort installiert: `dotnet build -c Release /p:TiaPortalDir="D:\Siemens\Automation\Portal V20"`.

## Exportieren (pro Projekt)

```powershell
src\TiaSync.Exporter.V20\bin\Release\net48\TiaSync.Exporter.V20.exe `
    --project "C:\TIA\Master\Master.ap20" --out "C:\TiaSync\export\Master"

src\TiaSync.Exporter.V20\bin\Release\net48\TiaSync.Exporter.V20.exe `
    --project "C:\TIA\Anlage_01\Anlage_01.ap20" --out "C:\TiaSync\export\Anlage_01"
```

- Statt `.ap20` geht auch ein Archiv `.zap20`; es wird in einen Temp-Ordner entpackt.
- Das Projekt wird ohne Oberfläche geöffnet, übersetzt (abschaltbar mit `--no-compile`) und **nie gespeichert**.
- Beim ersten Start fragt TIA Portal, ob die Anwendung zugreifen darf: mit *Ja* bzw. *Immer zulassen* bestätigen.
- Das Projekt darf nicht gleichzeitig in einem anderen TIA Portal geöffnet sein.
- Ergebnis: Ordner mit `manifest.json` (inkl. Zeitmessungen und Übersetzungsmeldungen) und je CPU
  `Tags/`, `Types/`, `Blocks/` mit SimaticML (`.xml`) und generierten Quellen (`.scl`, `.db`, `.udt`).

## Vergleichen

```powershell
dotnet run --project src\TiaSync.Cli -c Release -- compare `
    --master C:\TiaSync\export\Master --targets-dir C:\TiaSync\export --out C:\TiaSync\bericht.xlsx
```

Ohne TIA zum Ausprobieren mit den Beispieldaten:

```powershell
dotnet run --project src\TiaSync.Cli -- compare --master samples\Master --targets-dir samples --out bericht.xlsx
```

Eigenes Regelwerk: `tiasync rules --out regeln.json`, Datei anpassen, dann `compare ... --rules regeln.json`.

### Status je Objekt

| Status | Bedeutung |
| --- | --- |
| gleich | inhaltlich gleich (Leerzeichen, Einrückung, `VERSION` ignoriert) |
| kosmetisch | nur Kommentare oder Titel abweichend |
| nur Startwerte | DB mit gleicher Struktur, nur Start-/Aktualwerte abweichend |
| abweichend | Code, Schnittstelle, Struktur, Datentyp oder Variablenliste abweichend |
| fehlt in Anlage / nur in Anlage | Objekt nur auf einer Seite vorhanden |
| nicht vergleichbar | Exportfehler oder Know-how-Schutz |

Adressen in Variablentabellen werden standardmäßig ignoriert (Anlagen haben andere Adressen),
im Bericht aber als Hinweis gezählt. CPU- und Gerätenamen dürfen sich unterscheiden: bei einer CPU je
Projekt werden die CPUs automatisch einander zugeordnet.

## Übernahme aus dem Master

Die Übernahme läuft über denselben Openness-Worker. Vorher am besten einen Probelauf machen:

```powershell
# zeigt nur den Plan, ändert nichts, legt keine Sicherung an
src\TiaSync.Exporter.V20\bin\Release\net48\TiaSync.Exporter.V20.exe apply `
    --project "C:\TIA_Projects\L1\L1.ap20" --master-export "C:\TiaSync\export\Master1" `
    --objects FB_Motor,DB_Parameter --dry-run

# ausführen (alle Unterschiede: --all statt --objects)
src\TiaSync.Exporter.V20\bin\Release\net48\TiaSync.Exporter.V20.exe apply `
    --project "C:\TIA_Projects\L1\L1.ap20" --master-export "C:\TiaSync\export\Master1" --objects FB_Motor
```

In VS Code: `F5` → *Übernahme – Probelauf* bzw. *Übernahme – ausführen*.

Ablauf:

1. Projekt öffnen und als Archiv in `C:\TiaSync\backup` sichern (`--backup-dir`).
2. Anlage übersetzen, frisch exportieren und mit dem Master-Export vergleichen. Daraus entsteht der Plan.
3. Import in der richtigen Reihenfolge (Variablentabellen, UDTs, Global-DBs, FBs, FCs, OBs, Instanz-DBs).
   Fehlende Abhängigkeiten (z. B. ein FB zu einem Instanz-DB) werden automatisch mitgenommen.
   - Variablentabellen: Adressen der Anlage bleiben, Variablen nur in der Anlage bleiben erhalten.
   - Global-DBs: Struktur vom Master, Startwerte der Anlage bleiben (`--with-start-values` übernimmt sie vom Master).
4. Übersetzen. **Gespeichert wird nur ohne Fehler**, sonst wird das Projekt ohne Speichern geschlossen.
   Achtung: Hat die Anlage schon vorher Übersetzungsfehler, wird deshalb nie gespeichert.
5. Basislinie in `C:\TiaSync\baseline` aktualisieren, Protokoll (JSON) in den Backup-Ordner schreiben.

Objekte, die es nur in der Anlage gibt, werden nie gelöscht. Wurde ein Objekt seit der letzten Übernahme in der
Anlage geändert (laut Basislinie), fragt der Worker vor dem Überschreiben nach (`--yes` überspringt die Frage).

Plan ohne TIA aus vorhandenen Exporten anzeigen:
`tiasync plan --master <Export Master> --target <Export Anlage> --all`.
Basislinie im Bericht: `tiasync compare ... --baseline-dir C:\TiaSync\baseline`.

## Oberfläche

```powershell
dotnet run --project src\TiaSync.App
```

In VS Code: *Terminal → Aufgabe ausführen → Oberfläche starten* oder `F5` → *Oberfläche (TIA Multiprojekt Sync)*.

- **Anlagen:** Master-Projekt, Exportordner, Anzahl gleichzeitiger TIA-Instanzen und die Anlagen (aktiv, Name, Projekt).
  *Ordner durchsuchen* trägt alle Projekte eines Ordners ein, *Prüfen* zeigt, welche Exporte noch aktuell sind.
  Die Liste wird als `anlagen.json` gespeichert (dieselbe Datei wie bei `tiasync batch`).
- **Vergleichen** exportiert Master und Anlagen (mit Cache) und zeigt die Matrix: Zeilen = Objekte, Spalten = Anlagen,
  farbig wie im Excel-Bericht. Ein Klick auf eine Zelle zeigt rechts den Zeilenvergleich. ⚠ heißt: seit der letzten
  Übernahme in der Anlage lokal geändert. Der Excel-Bericht wird bei jedem Vergleich mit geschrieben.
- **Übernahme:** jede Zelle (Objekt × Anlage) hat ein eigenes Kästchen. Das Kästchen links in der Zeile wählt das Objekt in allen Anlagen, das im Spaltenkopf alle Unterschiede einer Anlage; *Abweichende auswählen* wählt alle abweichenden und fehlenden Objekte. Jede Anlage bekommt genau ihre angekreuzten Objekte. *Probelauf* zeigt den Plan,
  *Übernehmen…* zeigt ihn noch einmal und fragt nach. Danach wird automatisch neu verglichen.

Die Oberfläche ist mit Avalonia gebaut (XAML wie WPF). Sie baut mit dem normalen dotnet-SDK und läuft unter Windows
wie eine gewöhnliche Desktop-Anwendung; die Tests in `tests/TiaSync.App.Tests` laufen ohne Bildschirm.

## Mehrere Anlagen in einem Durchgang

Alle Anlagen stehen in einer Anlagenliste `anlagen.json` im Repository-Ordner (wird nicht eingecheckt,
Vorlage: `anlagen.beispiel.json`). Anlegen lässt sie sich so:

```powershell
dotnet run --project src\TiaSync.Cli -- batch init --master "C:\TIA_Projects\Master\Master.ap20" --scan "C:\TIA_Projects"
```

`--scan` trägt jedes `*.ap20` bis zwei Ordnerebenen tief als Anlage ein (der Master wird ausgelassen).
Danach die Liste prüfen: Namen kürzen, nicht benötigte Anlagen mit `"Enabled": false` abschalten.

| Befehl | Was passiert |
| --- | --- |
| `batch check` | Prüft die Liste und zeigt je Projekt, ob der letzte Export noch aktuell ist. Ohne TIA. |
| `batch compare` | Exportiert Master und Anlagen und schreibt `C:\TiaSync\berichte\Vergleich_<Datum>.xlsx`. |
| `batch apply --all --dry-run` | Zeigt für jede Anlage den Übernahmeplan. Ändert nichts. |
| `batch apply --all` | Fragt einmal nach und übernimmt dann in alle Anlagen mit Unterschieden. |

In VS Code: *Terminal → Aufgabe ausführen* → *Anlagen: prüfen*, *Anlagen: vergleichen*, *Anlagen: Übernahme Probelauf (alles)*.

- **Parallel:** Es laufen `Parallel` (Standard 3) TIA-Portal-Instanzen gleichzeitig, je Instanz grob 3–5 GB RAM.
  Mit `--parallel N` für einen Lauf ändern.
- **Cache:** Ein Projekt wird nur neu exportiert, wenn es seit dem letzten Export gespeichert wurde
  (Änderungszeiten im Projektordner, ohne `Logs`, `TMP`, `IM`, `UserFiles`, `AdditionalFiles\PLCM`; der Stand wird nach dem Export gemerkt) oder der Exporter neu gebaut wurde.
  `--refresh` erzwingt den Export. Warum neu exportiert wird, steht in der Ausgabe.
- **Auswahl:** `--only L1,L2` beschränkt einen Lauf auf diese Anlagen.
- **Lokale Anpassungen:** Anlagen, in denen ein zu übernehmendes Objekt seit der letzten Übernahme lokal
  geändert wurde, werden zurückgestellt. `--include-local-changes` nimmt sie trotzdem mit.
- **Sicherheit:** Jede Anlage wird vorher gesichert und nur gespeichert, wenn Import und Übersetzen fehlerfrei
  sind. Eine fehlgeschlagene Anlage hält die anderen nicht auf.
- **Openness-Freigabe:** `tiasync batch` startet den Exporter aus einem festen Ordner (`C:\TiaSync\bin\Exporter.V20`,
  Einstellung `ExporterInstallDir`) und kopiert ihn nur, wenn sich die exe inhaltlich geändert hat. In der TIA-Abfrage
  einmal **„Ja, alle“** wählen, dann bleibt die Freigabe bestehen, bis der Exporter selbst geändert wird.
- **Protokolle:** je Projekt und Lauf in `C:\TiaSync\export\_protokolle`, die Exporte in `C:\TiaSync\export\<Name>`.

## Stand

- [x] Vergleich für SCL-Bausteine, DBs, UDTs (über generierte Quellen) und Variablentabellen, mit Tests
- [x] Excel-Bericht (Übersicht als Matrix, Details mit Zeilenvergleich, Hinweise, Regeln)
- [x] Exporter V20, auf dem PG getestet (18.12.2026), echte Exporte in `samples/echt`
- [x] Übernahmeplan, Zusammenführen von Variablentabellen und DB-Startwerten, Basislinie (mit Tests)
- [x] Übernahme in TIA (`apply`): auf dem PG an einer Kopie von L1 getestet (18.12.2026)
- [x] Mehrere Anlagen: Anlagenliste, paralleler Export mit Cache, Gesamtbericht, Übernahme in alle (mit Tests,
      auf dem PG noch nicht getestet)
- [x] Oberfläche: Anlagenliste, Vergleichsmatrix, Detailvergleich, Übernahme (auf dem PG noch nicht getestet)
- [ ] PDF-Bericht, Laden
