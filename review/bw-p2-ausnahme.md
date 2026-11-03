# Kurzreview workflow-v1 1.2: Datenklassen-Ausnahmen, id-Muster (P5)

Reviewer: frisch gestartet, 04.11.2026. Auftrag: `team/bw-review-p2-ausnahme.md`. Gegenstand: main `b3d78cf..HEAD` (Merge `8229c47`, Bridge-Commits `aea6102`, `7138d23`). Grundlage: `contracts/workflow-v1.md` 1.2, `contracts/cmd.schema.json` 1.4, `AI-ROUTING.md` §5, Übergabe `team/bw-bridge-p2-done.md` (Nachträge 1.2, 1.2b). Ich habe gezielt gelesen: den vollständigen Diff in `bridge/src`, `contracts`, `AI-ROUTING.md`, dazu `PreCheck.cs` (Kopf, `CheckAusnahme`), `WorkflowService.cs` (Eingang, Vorprüfung, gesperrt-Pfad), `YamlValue` und die Testnamen in `AusnahmenTests`/`AusnahmenReaderTests`. Mit der frisch gebauten Debug-Bridge (`--vorpruefen`, nur im Scratch-Ordner, installierte Bridge nicht angefasst) habe ich eigene Dateien geprüft. Im Repo habe ich nur diese Datei geändert.

**Ergebnis:** Der Diff für 1.2 erfüllt die Prüfpunkte 1–3 ohne Befund. **Den Rules-Diff (`PreCheck.cs`, `Ausnahmen.cs`, `WorkflowPolicy.cs`) empfehle ich zur Freigabe.**
Daneben habe ich einen Befund „hoch“ im **Bestand** gefunden, außerhalb des Diffs (H-1). Ein Briefing aus dem Download-Ordner mit tief verschachteltem YAML-Kopf bringt die Bridge per Stack Overflow zum Absturz. Den neuen Parser von `ausnahmen.yaml` trifft das genauso. Das blockiert die Freigabe von 1.2 nicht. Vor `workflow.enabled: true` sollte H-1 aber behoben sein. Ist der Workflow schon aktiv, sollte die Korrektur sofort kommen.

**Tests:** `cd bridge; dotnet test HerdrBridge.slnx --blame-hang-timeout 60s`, einmal gelaufen, nicht parallel. Rules **246/246**, Bridge **949/949** grün, 0 übersprungen. Danach lief kein `testhost.exe` mehr (`tasklist` ohne Treffer). Achtung: `ReparsePoint_Ungueltig` zählt als bestanden, ist hier aber nicht wirklich gelaufen (N-1).

## Geprüft ohne Befund

1. **Wirkung nur auf `C_rot_cloud`:** `PreCheck.cs:520-530`. Eine greifende Ausnahme setzt allein `C_rot_cloud` von fehler auf hinweis. `CheckAusnahme` (`:558`) fügt sonst nur `C_ausnahme` hinzu. `C_secret`, `C_ip`, `C_host` und `C_mac` laufen unverändert. Der gesperrt-Pfad wertet weiter genau diese vier Codes aus (`WorkflowService.cs:539`, §5.1 unverändert). Tests: `AusnahmePlusSecret_BleibtGesperrt`, `AusnahmePlusIpHostMac_BleibenFehler`, `GueltigeAusnahme_AendertNurRotCloud`. Die Ampel kommt weiter allein aus den Stufen. Eine Ausnahme kann sie also höchstens von rot auf gelb heben, nie auf grün.
2. **Kein „Mitbringen“ durch das Briefing:** `Find` (`Ausnahmen.cs:93`) sucht nur in dem Set, das der Aufrufer liest. Im Dienst ist das fest `<Root>\config\ausnahmen.yaml` (`WorkflowService.cs:529`), Pfad und Inhalt kommen also nicht aus dem Briefing. Das Kopf-Feld `data.ausnahme` wählt nur eine ID, und auch die nur nach `^A-[0-9]{1,3}$`. Der Dateiname steuert nichts außer der id, die durch die Regex läuft. Treffer brauchen `projekt == id`, wobei die id schon gültig sein muss (`c.Id` ist null, wenn sie ungültig ist, `Find` gibt dann null). Dazu müssen `klasse`/`route` exakt zum Kopf passen und `bis` ≥ heute sein. `--ausnahmen` gibt es nur in der CLI. Ohne den Schalter gilt `Empty`.
3. **fail-closed beim Lesen:** Fehlt die Datei, gilt `Empty`. Ist sie ein Link (Reparse-Attribut oder `LinkTarget`), größer als 8 KB (Länge vor und nach dem Lesen), kein striktes UTF-8 oder nicht lesbar, gilt `Invalid` plus Warnung ohne Inhalt (`AusnahmenReader.cs`). Ungültig ist sie auch bei `v` ≠ 1, mehr als 20 Einträgen, einem fehlenden oder falschen Feld, einer doppelten ID oder einem doppelten YAML-Schlüssel (`Ausnahmen.cs:37-90`). Dann gibt es keine Ausnahme, und bei gesetztem `data.ausnahme` meldet `C_ausnahme` fehler. Selbst geprüft: Alias-Bombe → gültig und leer, ohne Speicherproblem. `bis: 2026-02-30` → ungültig. 1300 verschachtelte Maps und 3500 verschachtelte Sequenzen → ungültig. Ab etwa 3800 Ebenen stürzt der Prozess ab, siehe H-1.
4. **Datum:** „Heute“ ist `DateOnly.FromDateTime(Now.UtcDateTime)`, also UTC aus der Eingabe. `bis` gilt inklusive (`e.Bis >= today`, Test `BisHeute_GiltNochAbgelaufenNicht`). Die Rules sind rein, I/O und Uhr kommen nur vom Aufrufer.
5. **id-Muster:** `^[a-z][a-z0-9-]{0,25}$` steht an allen Stellen, die eine id prüfen: Eingangs-Dateiname und Kopf-`id` (`WorkflowService.cs:220/223`), `A_id` sowie `c.Id` (`PreCheck.cs:486/499`), `WorkflowPolicy.IsValidId`, `CommandParser.ProjectIdPattern` (für `briefing_decision` und `session_close`), `AusnahmenSet` (`projekt`), `cmd.schema.json` (beide `id`) und `workflow-v1` §3 und §4.2. `repo` und `workspace` behalten `^[a-z0-9][a-z0-9-]{0,39}$` (`PreCheck.cs:1176`). Ich habe nach `{0,39}` und `a-z0-9][a-z0-9` in `bridge/src`, `contracts`, `tools`, `ha`, `leitstand` und `workflow` gesucht. Übrig sind nur `repo`/`workspace` und die eigenen Muster von `JobCatalog` und `job_id`. Ein altes id-Muster ist nirgends stehen geblieben.
6. **Auslegungen 1–5 der Übergabe:** Alle fünf sind fail-closed und eindeutig. Ich empfehle, sie so in den Vertrag zu übernehmen.

## Befunde

### H-1 (hoch, Bestand, außerhalb des Diffs): Tief verschachtelter Flow-YAML im Kopf bringt die Bridge per Stack Overflow zum Absturz
- **Beleg:** Die Debug-Bridge prüft mit `--vorpruefen` eine Datei mit dem Kopf `---\nbriefing: 1\nid: demo\nx: [[[…]]]\n---`, das sind 3800, 4000 oder 4050 Ebenen und weniger als 8 KB. Das Ergebnis ist jedes Mal `Stack overflow. at YamlDotNet.Core.Scanner.FetchMoreTokens()`, und der Prozess endet. Bei 3000 Ebenen kommt sauber `A_kopf`. Das Review P2 (Punkt 10) hat nur bis 3000 getestet. Block-Verschachtelung (`- - - …`, 3900 Ebenen) bleibt harmlos. `ausnahmen.yaml` mit 3800 Ebenen `[` stürzt ebenso ab.
- **Stellen:** Kopf beim Eingang `WorkflowService.cs:444-445`, Vorprüfung `PreCheck.cs:322-323`, neu `Ausnahmen.cs` (`Parse`). Ein `StackOverflowException` lässt sich in .NET nicht fangen, `catch` und `Guard` helfen nicht.
- **Folge:** Eine Datei `briefing-<x>.md` im Download-Ordner reicht, dafür genügt ein Browser-Download. Die Bridge stürzt dann beim Abgleich ab, und die Datei bleibt liegen, weil das Verschieben erst nach der Prüfung kommt. Nach jedem Neustart stürzt sie im nächsten Abgleich wieder ab. Damit fallen alle Bridge-Funktionen aus, auch Power, Jobs und HA. Bei `ausnahmen.yaml` schreibt nur Tobias, dort ist es nur ein Robustheitsproblem. Nicht belegt: Den Dienst selbst habe ich nicht laufen lassen. Die CLI nutzt aber dieselben Funktionen, und auch die Threads im Dienst haben unter Windows standardmäßig 1 MB Stack.
- **Empfehlung:** Ein gemeinsamer Helfer in `HerdrBridge.Rules` prüft vor jedem YamlDotNet-Aufruf auf YAML aus Dateien die Flow-Tiefe. Er zählt `[`/`{` minus `]`/`}`, und liegt das Maximum über 64, gilt die Datei als ungültig (`A_kopf`, `Invalid`). Anführungszeichen darf er grob ignorieren, falsch-positiv wird es nur bei vielen Klammern in Strings, und das ist fail-closed. Gelten soll das für Eingang, PreCheck, `Ausnahmen`, `ProjectRegister` und `workflow.yaml`. Dazu Tests mit 4000 und 8000 Ebenen. Alternativ oder zusätzlich: das Parsen auf einem eigenen Thread mit großem Stack (≥ 16 MB). Bei 8 KB Eingabe ist die Tiefe auf etwa 4100 begrenzt. Der Fix ändert `PreCheck.cs` und ist damit selbst freigabepflichtig.

### M-1 (mittel): `AI-ROUTING.md` §5 beschreibt noch das Verhalten vor 1.2
- **Beleg:** `AI-ROUTING.md:58`: „Die Vorprüfung meldet `C_rot_cloud` (rot); Tobias nimmt von Hand an.“ Seit 1.2 gilt bei gültigem Eintrag aber: `C_rot_cloud` = hinweis, `C_ausnahme` = hinweis, Ampel höchstens gelb (workflow-v1 §4.2, §9a; CLI-Probe der Übergabe: Ampel gelb).
- **Folge:** Tobias erwartet bei A-1 eine rote Ampel und sieht eine gelbe. Umgekehrt merkt er nicht, dass eine rote Ampel ab jetzt heißt: Die Ausnahme greift nicht, weil der Eintrag fehlt, abgelaufen ist oder die Datei ungültig ist.
- **Empfehlung (Koordinator):** Den Satz ersetzen: „Mit gültigem Eintrag in `ausnahmen.yaml` meldet die Vorprüfung `C_ausnahme` und `C_rot_cloud` als hinweis (Ampel höchstens gelb), ohne gültigen Eintrag bleibt `C_rot_cloud` fehler. Annahme immer von Hand.“

### N-1 (niedrig): Reparse-Test läuft auf diesem Rechner nicht, zählt aber als bestanden
- **Beleg:** `AusnahmenReaderTests.cs:75-86` endet mit `return`, wenn sich kein Symlink anlegen lässt. Hier wird `New-Item -ItemType SymbolicLink` abgelehnt („Administratorrechte erforderlich“), der Test lief also nicht wirklich. Der Code (`Attributes` des Links selbst plus `LinkTarget`) ist plausibel, aber unbelegt. Der Ordner `config` selbst wird nicht auf Junction geprüft. Er liegt allerdings unter `WORKFLOW_ROOT`, in Tobias' Bereich.
- **Empfehlung:** Den Test als übersprungen melden lassen (z. B. `Assert.Skip`/dynamisches Skip), statt still zu bestehen. Oder ihn mit einer Junction (`mklink /J`, ohne Admin) für den Ordner ergänzen.

### N-2 (niedrig, Hinweis): Die Ausnahme hängt allein an der id
- Jede Datei `briefing-haushaltsbuch-angleichung.md` im Download-Ordner mit `data.ausnahme: A-1`, `rot`/`cloud` bekommt den hinweis statt fehler, egal woher sie kommt. Das ist so gewollt, ein Briefing ist nicht signiert. Die Annahme bleibt Tobias' Handentscheidung, und die harten Sperren (Secret, IP, Host, MAC) bleiben. Tobias sollte das wissen: Gelb bei dieser id heißt nicht „von mir geschrieben“.

### N-3 (niedrig, Vertrag): `klasse: gelb` und `route: gemischt` haben keine Prüfwirkung
- `C_rot_cloud` greift nur bei `rot` + `cloud` (`PreCheck.cs:521`). Einträge mit `gelb` oder `gemischt` erzeugen nur den Hinweis `C_ausnahme`, das ist für die Checkliste C2 relevant. Empfehlung: In §9a einen Satz dazu, damit niemand eine weitere Wirkung erwartet.

## Empfehlung zur Freigabe

- **Rules-Diff 1.2 (`PreCheck.cs`, `Ausnahmen.cs`, `WorkflowPolicy.cs`): freigeben.** Für diesen Diff gibt es keinen Befund „hoch“ oder „mittel“.
- **H-1** als eigenen, kleinen Rules-Fix beauftragen, vor `workflow.enabled: true` (bzw. sofort, falls schon aktiv). M-1 behebt der Koordinator im Text, N-1 bis N-3 nach Belieben.

## Nachprüfung H-1 (Fix `bb9b15e`, Merge `a1784ab`) und N-1

04.11.2026, nur H-1 und N-1. Gelesen: `YamlGuard.cs` und alle Aufrufe, die Teständerungen und der Nachtrag in `team/bw-bridge-p2-done.md`. Geprüft habe ich mit der frisch gebauten Debug-Bridge (`--vorpruefen`). Dazu kam eine eigene Probe-Konsole im Scratch-Ordner. Sie ruft `YamlGuard.IsTooDeep` und YamlDotNet getrennt auf, aus derselben `HerdrBridge.Rules.dll` und `YamlDotNet.dll`. Im Repo habe ich nur diese Datei geändert.

**Ergebnis: H-1 ist nicht behoben.** Ein Briefing-Kopf mit 7,6 KB kommt am Guard vorbei und bringt den Prozess weiter per Stack Overflow zum Absturz (H-1b). N-1 ist erledigt.

**Tests:** einmal mit `--blame-hang-timeout 60s` gelaufen, Exit 0. Rules **249/249**, Bridge **954 bestanden + 1 übersprungen** (`ReparsePoint_Ungueltig`). Danach lief kein `testhost.exe` mehr.

### Ohne Befund
1. **Abdeckung:** Der Guard steht vor jedem YamlDotNet-Aufruf auf Datei-YAML. Das sind Eingang (`WorkflowService.cs:444`), `PreCheck.cs:322`, `Ausnahmen.cs:51`, `ProjectRegister` (`WorkflowModels.cs:53`), `WorkflowSettings` (`:116`), `BridgeConfig.cs:38` und `JobCatalog.cs:81`. Weitere YamlDotNet-Aufrufe gibt es in `bridge/src` nicht, gesucht nach `YamlStream`, `DeserializerBuilder` und `Deserialize<`. Der Guard wirft `YamlException`, und die fangen alle Aufrufer schon ab, fail-closed.
2. **Grenze 64:** `IsTooDeep` addiert je Zeile Einrückung, führende `- `-Folge und offene Flow-Klammern. Liegt die Summe über 64, ist die Datei ungültig. Die Schleife ist linear, ohne Rekursion.
3. **Meine Proben per CLI:** Die Köpfe mit 3800 und 4000 Ebenen `[` ergeben jetzt sauber `A_kopf` „kein lesbares YAML“, ohne Absturz. Bei 8000 Ebenen kommt `A_kopf` „Kopf endet nicht … 8 KB“. `ausnahmen.yaml` mit 3800 und 4000 Ebenen ist ungültig, mit 8000 Ebenen greift die Größenprüfung.
4. **N-1:** `[SymlinkFact]` meldet den Test jetzt als übersprungen, wenn sich kein Symlink anlegen lässt. Hier ist er übersprungen, die Reparse-Prüfung ist also weiter nicht durch einen Lauf belegt. Das steht so offen in der Übergabe. Den Hinweis, dass eine Junction für eine Datei nicht geht, nehme ich an. Erledigt.

### H-1b (hoch): Der Guard lässt sich umgehen, der Absturz bleibt innerhalb von 8 KB
- **Block-Verschachtelung über `? `:** Der Guard zählt `- ` nur am Zeilenanfang und `? ` gar nicht. `x:\n ` gefolgt von `"? - "` × n verschachtelt n Ebenen in einer Zeile, je Ebene 4 Zeichen, der Guard sieht Tiefe 2. `"- ? "` × n verhält sich genauso.
  - **Beleg per CLI:** Ein Kopf `---\nbriefing: 1\nid: demo\nx:\n ` + `"? - "`×1900 + `a\n---` (**7650 B**, also unter der 8-KB-Grenze) ergibt `Stack overflow. at YamlDotNet.Core.Parser.ParseNode(…)`, und der Prozess endet. Mit `ausnahmen.yaml` (×1900) passiert dasselbe.
  - **Grenze:** Bei ×1500 kommt noch sauber `A_kopf`, weil YamlDotNet mit `MaximumRecursionLevelReachedException` abbricht. Die Probe-Konsole bestätigt: Bei `"? - "`×2000 meldet der Guard `IsTooDeep = false`, danach folgt der Stack Overflow in `Parser.ParseNode`.
  - **Folge:** wie bei H-1. Eine Datei `briefing-<x>.md` im Download-Ordner führt zu einer Absturzschleife der Bridge. Der Eingang nutzt denselben Guard und `YamlStream` (`WorkflowService.cs:444-445`).
- **`]` in Kommentar oder Anführungszeichen:** Ein `]`/`}` in einem Kommentar oder String senkt den Zähler, YamlDotNet sieht dort aber keine Klammer. `[[…[ #]]…]` je Zeile sowie `["]", [ "]", […` bleiben deshalb für den Guard unter 64.
  - **Proben:** 100 echte Ebenen kommen am Guard vorbei und werden geparst. In 8 KB passen so höchstens etwa 2650 Ebenen (Kommentar) bzw. 1150 (Anführungszeichen). Dort bricht YamlDotNet mit `MaximumRecursionLevelReachedException` sauber ab, also kein Absturz innerhalb von 8 KB.
  - **Dateien ohne Größengrenze:** `projects.yaml`, `workflow.yaml`, `jobs.yaml` und `bridge.yaml` werden ohne Größengrenze gelesen (`File.ReadAllText`). Dort stürzt die Kommentar-Variante mit 4000 Ebenen (12 KB) im Scanner ab (Probe-Konsole). Diese Dateien pflegt nur Tobias, das ist niedriger zu gewichten, bleibt aber ein Absturz.
- **Ursache:** Ein Zähler über Zeichen kann die YAML-Grammatik nicht nachbilden. Indikatoren mitten in der Zeile (`? `, `- ` nach `? `, `: ` mit Block-Inhalt) und Zeichen in Kommentaren und Strings lassen sich nicht vollständig erfassen.
- **Empfehlung:**
  - **(a) Tragend:** Alle YamlDotNet-Aufrufe in einem gemeinsamen Helfer bündeln, z. B. `YamlGuard.Run(Func<T>)`. Er führt den Aufruf auf einem eigenen Thread mit großem Stack aus (`new Thread(…, 256 * 1024 * 1024)`, `Join`) und gibt Ausnahmen weiter. Mit 1 MB stürzt es bei etwa 1500–3800 Ebenen ab. Die Tiefe ist durch die Eingabelänge begrenzt, bei 8 KB also auf unter etwa 8000 Ebenen. Ein großer Stack schließt den Absturz damit unabhängig von der Syntax aus.
  - **(b)** Eine Größengrenze, z. B. 64 KB, auch für `projects.yaml`, `workflow.yaml`, `jobs.yaml` und `bridge.yaml`. Sonst hilft auch (a) nur bis zu einer bestimmten Länge.
  - **(c)** Den Guard als frühen Filter behalten. Zusätzlich sollte er `? ` und `- ` überall in der Zeile zählen, nicht nur am Anfang, und `]`/`}` nur außerhalb von `#…`-Kommentaren und Anführungszeichen abziehen. Grob genügt das, fail-closed.
  - **(d)** Tests mit `"? - "`×1900 und `"- ? "`×1900 im Kopf (Eingang und PreCheck) und in `ausnahmen.yaml`. Dazu die Kommentar-Variante mit 4000 Ebenen in `projects.yaml`. Diese Tests würden heute den Testhost beenden. Sie belegen den Fix also erst, wenn (a) umgesetzt ist.

### Freigabe-Empfehlung Rules-Diff gesamt (1.2 + H-1)
- **1.2 (`PreCheck.cs` Ausnahme und `A_id`, `Ausnahmen.cs`, `WorkflowPolicy.cs`): weiterhin freigeben.**
- **H-1-Fix (`YamlGuard.cs` und die Aufrufe): als Verbesserung übernehmen,** er schließt die reine Flow- und `- `-Verschachtelung. **Aber nicht als Behebung von H-1 abnehmen.**
- **`workflow.enabled: true` erst nach H-1b (a) und (d).** Ist der Workflow schon aktiv, die Korrektur sofort beauftragen. Der Fix ändert wieder Rules (`YamlGuard.cs`) und ist damit freigabepflichtig. Danach bitte erneut kurz nachprüfen lassen.

## Nachprüfung H-1b (Fix `09c0a3c`, Merge `d6ea97e`)

04.11.2026, nur H-1b. Gelesen habe ich `YamlGuard.cs`, `Core/YamlFile.cs`, alle Aufrufe und die Teständerungen. Geprüft habe ich mit der frisch gebauten Debug-Bridge (`--vorpruefen`) und mit der Probe-Konsole im Scratch-Ordner, die `HerdrBridge.Rules.dll` und `YamlDotNet.dll` aus dem Build lädt. Im Repo habe ich nur diese Datei geändert.

**Ergebnis: H-1b ist behoben.** Den Absturz schließt jetzt der große Stack aus, nicht mehr der Frühfilter, und das unabhängig von der Syntax. Ohne Befund hoch oder mittel.

**Tests:** einmal mit `--blame-hang-timeout 60s` gelaufen, Exit 0. Rules **254/254**, Bridge **960 bestanden + 1 übersprungen** (Symlink, N-1). Danach lief kein `testhost.exe` mehr.

### Ohne Befund
1. **Jeder YamlDotNet-Aufruf läuft über `YamlGuard.Run`:** Eingang (`WorkflowService.cs:444`), `PreCheck.cs:322`, `Ausnahmen.cs:51`, `WorkflowModels.cs:53/115` (Register, Einstellungen), `BridgeConfig.cs:41` und `JobCatalog.cs:82`. In den übrigen Dateien, die YamlDotNet erwähnen (`Program.cs`, `JobService.cs`), steht es nur in `catch`-Klauseln. Sonst nutzt kein Projekt in `bridge/src` YamlDotNet.
2. **64-KB-Grenzen:** `Run` prüft vor dem Parse die Länge in Zeichen und in UTF-8-Bytes. `YamlFile.ReadAllText` prüft die Dateigröße schon vor dem Lesen (`projects.yaml`, `workflow.yaml`, `jobs.yaml`, `bridge.yaml`, auch `--register`). Überschreitungen landen über `IOException` in den bestehenden Fehlerpfaden. Probe `projects.yaml` mit 100 KB → `B_register` fehler. Kopf und `ausnahmen.yaml` bleiben bei 8 KB.
3. **Proben per CLI:** Je für Kopf, `ausnahmen.yaml` und `projects.yaml` (`--register`) habe ich diese Muster geprüft:
   - `? - `×1900 und `- ? `×1900 (7,6 KB)
   - Kommentar-Variante mit 4000 Ebenen (12 KB)
   - Anführungszeichen-Variante mit 4000 Ebenen (28 KB)
   - mehrzeiliger String mit 4000 Ebenen (44 KB)
   - `[`×4000
   - `? - `×16000 (64 KB)

   **Kein Absturz**, Exit 0 überall. Das Ergebnis ist jeweils `A_kopf` fehler, „ausnahmen.yaml ungültig/größer als 8 KB“ bzw. `B_register` fehler.
4. **Der Stack trägt auch ohne Filter:** Mit dem Frühfilter umgangen habe ich direkt auf einem Thread mit `YamlGuard.StackBytes` geparst. Das sind die tiefsten Eingaben, die 64 KB erlauben: `[`×32000, `? - `×16000 und `- ? `×16000. Ergebnis: sauber `MaximumRecursionLevelReachedException`, kein Absturz. Der Commit des Prozesses lag dabei in der Spitze bei 39–65 MB (einschließlich Heap).
5. **Speicher:**
   - **Nur reserviert:** Ein Aufruf mit normalem YAML belegt nicht 256 MB, sondern nur den genutzten Stack. Bei 20 gleichzeitigen `Run` (je 300 ms) stieg der Commit des Prozesses auf **27 MB**, die Zahl der Threads auf 50. Die 20 × 256 MB sind also nur Adressraum, kein Commit.
   - **Kein Commit-Druck:** Das Commit-Limit vom 03.11. wird dadurch nicht berührt.
   - **Keine Thread- und Handle-Lecks:** 24.000 Aufrufe, davon ein Drittel mit Exception im Parse. Danach liefen weiter 8 Threads, die Handles blieben bei 214–215 und der Commit stabil bei 24–31 MB, ohne Anstieg über die Runden. Der Thread wird je Aufruf mit `Join` beendet und als `IsBackground` angelegt, Exceptions kommen mit `ExceptionDispatchInfo` und gleichem Typ beim Aufrufer an. Die bestehenden `catch`-Filter greifen also weiter.

### N-4 (niedrig, Hinweis): Der Frühfilter bleibt umgehbar, ohne Folgen
- Der Zustand „in Anführungszeichen“ wird je Zeile zurückgesetzt. Ein mehrzeiliger String mit `]` in der Folgezeile senkt deshalb den Zähler. 100 echte Ebenen kommen durch (`IsTooDeep = false`), ab etwa 1000 Ebenen bricht YamlDotNet selbst mit `MaximumRecursionLevelReachedException` ab, bei 70 KB greift die Größengrenze. Da (a) trägt, ist das ohne Folgen. Empfehlung: nichts tun, oder im Kommentar „Frühfilter, nicht vollständig“ belassen. Das steht so schon in der XML-Doku.
- `thread.Join()` hat kein Zeitlimit. Ein sehr langsamer Parse würde den Aufrufer blockieren. Mit 64 KB Eingabe und dem Alias-Test aus P2 sehe ich dafür keinen Fall, also nur zur Kenntnis.

### Freigabe-Empfehlung Rules-Diff gesamt (1.2 + H-1 + H-1b) und `enabled`
- **Rules-Diff gesamt freigeben:** `PreCheck.cs` (Ausnahme, `A_id`, `Run`), `Ausnahmen.cs`, `WorkflowPolicy.cs`, `WorkflowModels.cs` und `YamlGuard.cs`.
- **`workflow.enabled: true`: aus Sicht von H-1/H-1b möglich.** Davor zwei Punkte:
  - Die installierte Bridge muss auf diesen Stand gebracht werden. Meine Proben liefen nur gegen die Debug-Bridge, die installierte habe ich nicht angefasst.
  - Den Reparse-Test (N-1) einmal mit Rechten laufen lassen, wenn Tobias ihn belegt haben will.
