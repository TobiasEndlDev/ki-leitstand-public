# Review briefing-workflow P1, Bridge-Teil (P5, kurz)

Reviewer: frisch gestartet, 03.11.2026. Umfang nach `team/bw-review-p1.md`. Gegenstand: Branch `bridge-dev` auf `4db4861`, Diff `main...bridge-dev`. Grundlage: `contracts/power-v1.md` v1.2, `contracts/cmd.schema.json` v1.1, Übergabe `team/bw-bridge-p1-done.md`. Kurzreview: gelesen wurden `PowerRules.cs`, `PowerService.cs`, `PowerPlatform.cs`, `register-autologon-lock.ps1` und die Änderungen in Commands/Mqtt/Config/Program. Die Tests habe ich nur nach Namen und Fallliste durchgesehen.

**Ergebnis:** Kein Befund „hoch“. Über MQTT wirkt die neue Befugnis nur auf „Standby erlaubt/nicht“, die Leerlaufdauer (10–240 min) und den Halt (0/30/60/120 min). Kein Standby bei `fehlt`, `ungueltig`, fehlender Quelle, `enabled: false` oder `suspend: false` (nur simuliert). Einen Befund stufe ich als „mittel“ ein: Schicht 2 der Sperre bleibt offen, wenn Werte nicht lesbar sind.

**Tests** (`dotnet test bridge/HerdrBridge.slnx` im Worktree, nichts geändert): Rules **29/29**, Bridge **846/846** grün.

## Geprüft ohne Befund

1. **Befugnis begrenzt:** `herdr/config/power` wird nur bei `enabled` abonniert (`MqttConnectionService.cs:140-143`) und sonst ignoriert (`PowerService.cs:163`). Eine ungültige Regel verwirft die letzte gültige (`PowerService.cs:176-180`). Bei `rule is null` oder `wach_halten` gibt es immer `wach_regel` und keine Ankündigung (`PowerService.cs:376-380`). Fehlende Quellen zählen als Blocker: `eingabe` bei `null` (Z. 421), `agent:unbekannt` (Z. 427-429), Strata `Unknown` oder TCP-Tabelle `null` → `ki_anfrage` (Z. 459). Bei `suspend: false` steht statt des Aufrufs nur das Audit (Z. 486-499). Vor dem Suspend wird nach 2 s erneut ausgewertet (Z. 479-483).
2. **Rules:** Rein, ohne I/O. Die Uhr gibt der Aufrufer vor. Duplikat-Schlüssel weist der Parser ab (`AllowDuplicateProperties = false`). Größe wird in Byte gemessen. `v` und `idle_min` müssen Ganzzahlen sein (keine Strings, kein `30.5`). Die Gründe sind gegen §3 vollständig, `unlesbar` gilt nur mit `wach_halten`. `ts` muss UTC mit `Z` sein und darf höchstens 5 min in der Zukunft liegen.
3. **Win32/Prozesse:** Die P/Invoke-Aufrufe sind die genannten fünf plus die nötigen Hilfsaufrufe `OpenProcessToken`, `LookupPrivilegeValueW`, `GetCurrentProcess`, `CloseHandle` und `WTSFreeMemory` (`PowerPlatform.cs:245-282`). Keine Shell. `powercfg` startet mit absolutem Pfad aus `SystemDirectory`, `ArgumentList` und `UseShellExecute = false`, das Zeitlimit von 10 s beendet den Prozess (Z. 290-333). Ausgewertet werden nur Hex-Werte. `ERROR_NOT_ALL_ASSIGNED` wird beachtet (Z. 183). In Log und Audit stehen nur Status-Codes und Exception-Typen, keine Inhalte und kein `nic_name`.
4. **Allowlist:** `power_hold` ist die einzige neue Aktion (`CommandModels.cs`, Schema-Enum mit sechs Einträgen). Sie läuft über denselben gemeinsamen Pfad wie die anderen Aktionen: Topic-Abgleich, retained, `stale_ts`/`future_ts`, Replay über `RequestIdStore` (`CommandProcessor.cs:50-90`). Erst danach kommen `not_enabled` und das Rate-Limit 1/s plus 1 je 30 s (Z. 197-211). Für `minutes` gilt nur eine Ganzzahl aus {0, 30, 60, 120} (`PowerRules.cs:159-164`).
5. **Schicht 1 (Skript):** Der Aufgabentext ist fest und registriert wird nur mit `-Register`. Trigger ist „bei Anmeldung“ des eigenen Benutzers mit `RunLevel Limited`. Ist die Laufzeit nicht lesbar, wird gesperrt (fail-safe). Gesperrt wird nur bei `AutoAdminLogon = 1`, sodass eine spätere manuelle Anmeldung (Laufzeit ≥ 5 min) nicht sperrt. Das Kennwort wird nie gelesen.

## Befunde

### M-1 (mittel) – Schicht 2 (§9) bleibt offen, wenn Sitzung oder Eingabe nicht lesbar ist
- **Datei:** `bridge/src/HerdrBridge/Power/PowerService.cs:280-288`, außerdem Z. 290-294
- **Szenario:** Kaltstart mit Autologon, die Systemlaufzeit liegt unter 10 min. Liefert `WTSQuerySessionInformation` nichts oder unbekannte Flags (`PowerPlatform.cs:79-101`) oder ist `GetLastInputInfo` fehlgeschlagen, dann sperrt die Bridge nicht. Das ist absichtlich so (Übergabe Nr. 6), widerspricht aber der Vorgabe „Fehler führen zu Sperren statt Offenbleiben, wo möglich“. Scheitert `LockWorkStation`, steht das nur im Log, nicht im Audit. HA (Schicht 3) erfährt also nichts davon.
- **Vorschlag:** Bei Laufzeit < 10 min und nicht lesbarer Sitzung bzw. Eingabe trotzdem sperren. Eine schon gesperrte Sitzung erneut zu sperren schadet nicht. Den Fall `Locked: true` weiter auslassen. Einen Sperrfehler zusätzlich als Audit melden (z. B. `autologon_lock` mit `Outcome: "error"`). Der Testfall `AutologonLock_NotWhenSessionAlreadyLocked_OrUnreadable` (`PowerTests.cs:555`) muss dann angepasst werden.

### N-1 (niedrig) – Manuelle Anmeldung kurz nach dem Kaltstart kann eine zweite Anmeldung erzwingen
- **Datei:** `PowerService.cs:285`
- **Szenario:** Ohne Autologon meldet sich Tobias innerhalb von 10 min nach dem Start mit Kennwort/PIN an und berührt danach nichts, bis die Bridge startet. Die letzte Eingabe (Enter auf dem Anmeldebildschirm) liegt dann etwa zur Anmeldezeit, also gilt `inputAge ≥ SinceLogon − 5 s`, und die Bridge sperrt. Ob `GetLastInputInfo` Eingaben auf LogonUI mitzählt, konnte ich nicht prüfen. Die Abweichung geht nur in die sichere Richtung (Bedienung), ist also kein Sicherheitsproblem.
- **Vorschlag:** Bei der ersten Abnahme einmal beobachten. Falls es stört, Schicht 2 wie Schicht 1 zusätzlich an `AutoAdminLogon = 1` binden. Das ist nur Lesen der Registry und kein Kennwort.

### N-2 (niedrig) – Sperre erst nach `SetPowerDiscoveryAsync`
- **Datei:** `PowerService.cs:211-218`
- **Szenario:** `SetPowerDiscoveryAsync` wartet auf `_gate` des Hubs. Hält ein MQTT-Publish das Gate lange oder wirft der Aufruf, wird die Sperre verzögert oder entfällt ganz, weil `ExecuteAsync` endet.
- **Vorschlag:** `TryAutologonLockAsync` als ersten Schritt ausführen, vor Discovery und MQTT.

### N-3 (niedrig) – Eine wiederholt fehlschlagende Selbstprüfung blockiert die Auswertung
- **Datei:** `PowerService.cs:223-234`
- **Szenario:** Wirft `SelfCheckAsync` eine nicht abgefangene Ausnahme, wird `_lastSelfCheck` nicht gesetzt. In jeder Runde wird dann erneut geprüft, und `TickAsync` läuft nie. Es gibt keinen Standby (sicher), aber `herdr/state/power` veraltet ohne Hinweis.
- **Vorschlag:** Selbstprüfung und Tick in getrennten `try`-Blöcken ausführen und `_lastSelfCheck` auch bei Fehler setzen (Ergebnis `unbekannt`).

### N-4 (niedrig) – `powercfg` wird bei Bridge-Ende nicht beendet
- **Datei:** `PowerPlatform.cs:323-327`
- **Szenario:** Wird das äußere `ct` abgebrochen, greift der `when`-Filter nicht. Der Prozess bleibt bis zu seinem eigenen Ende stehen. Er liest nur, deshalb geringe Bedeutung.
- **Vorschlag:** In beiden Fällen `Kill` aufrufen, mit try/catch.

### N-5 (niedrig) – `nic_wecken` per Teilzeichenfolge
- **Datei:** `PowerPlatform.cs:371-374`
- **Szenario:** Ist `nic_name` kurz oder allgemein (z. B. „Intel“), ergibt ein anderes weckfähiges Gerät `ok`.
- **Vorschlag:** Zeilenweise auf exakte Übereinstimmung (getrimmt, ohne Groß-/Kleinschreibung) vergleichen.

### N-6 (niedrig) – `PowerHold.Validate` ist toter Code mit schwächerer Prüfung
- **Datei:** `bridge/src/HerdrBridge.Rules/PowerRules.cs:166-215`
- **Szenario:** Produktiv wird nur `TryReadMinutes` genutzt (`CommandParser.cs:198`). `Validate` prüft `ts` nur auf die Länge. Sollte es später jemand statt des Parsers verwenden, entfallen die ts-Prüfung und die Prüfung des Topics.
- **Vorschlag:** Entfernen oder deutlich als reine Testhilfe kennzeichnen.

### N-7 (niedrig) – Lücken in den Tests
- Rules: Es fehlen Negativtests für ein fehlendes Pflichtfeld (je Feld), für `gruende` als Nicht-Array (`bad_gruende`) und für Nicht-String-Einträge in `gruende`. Der Code deckt diese Fälle ab (`PowerRules.cs:72-99`), es fehlt nur der Beleg.
- `power_hold`: Es gibt keine Tests speziell für Replay, `stale_ts`, `future_ts`, retained oder `topic_mismatch`. Der gemeinsame Pfad ist durch die Phase-4-Tests abgedeckt, ein Test mit `power_hold` würde die Zusage belegen.
- `JobCatalogTests.RepoCatalog_ParsesThreeVoiceJobs` (`Phase4UnitTests.cs:87-88`) liest jetzt ein Fixture statt des Repo-`jobs.yaml`. Damit prüft der Test das echte `jobs.yaml` nicht mehr. Die Übergabe sagt dazu „Erwartung unverändert“, das stimmt für die Erwartung, aber nicht für den Gegenstand des Tests. Ein eigener Test für den leeren Repo-Katalog wäre sinnvoll.

### Hinweis (keine Stufe)
- Eine retained Regel `schlafen_erlaubt` gilt unbegrenzt, auch wenn HA ausfällt, weil `ts` nur nach oben begrenzt ist. Das entspricht dem Vertrag (§3, „HA entscheidet“). Falls gewünscht, kann der Koordinator in einer späteren Vertragsversion ein Höchstalter oder die Kopplung an `homeassistant/status` ergänzen.
- Schicht 1 sperrt bei < 5 min Laufzeit, Schicht 2 bei < 10 min. Die beiden Schichten sind unabhängig voneinander, das ist so in Ordnung. Ist Schnellstart an, ist die Laufzeit in beiden Schichten nicht zurückgesetzt. Das deckt die Selbstprüfung `ruhezustand_aus` als Warnung ab.

## Nicht geprüft
- Echte Sperre und echter Standby. Das WTS-Sperrflag ist im gesperrten Zustand ungetestet (siehe Übergabe), ebenso ob `GetLastInputInfo` LogonUI-Eingaben mitzählt (N-1).
- Registrierung und Lauf der Aufgabe aus Schicht 1, auch ob Adminrechte nötig sind. Gelesen habe ich nur den Text, `-Check` und `-WhatIf` habe ich nicht ausgeführt.
- Mosquitto-ACL (`herdr/config/#` nur für HA schreibbar). Sie liegt außerhalb des Diffs.
- HA-Seite (Schicht 3, Veröffentlichung der Regel, Push mit Abbrechen).
- Die Testinhalte im Einzelnen: Ich habe die Fallliste gelesen, nicht jede Zusicherung.
- Ausgabeformat von `powercfg /query` für die ausgeblendete Einstellung Konsolensperre auf diesem PC.
