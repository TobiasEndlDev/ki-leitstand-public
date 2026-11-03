# Auftrag Bridge-Entwickler: briefing-workflow Phase 1 (Strom und Bereitschaft)

Von: Koordinator · Stand: 03.11.2026 · Modell: Sonnet · Rolle: Prompt **P3** in `prompts-lokale-ki-v1.md` (Abschnitte Technik/Qualität gelten). Dein Kontext ist frisch.

**Kontingent ist knapp:** Lies nur, was du brauchst. Je Regel ein fokussierter Test, kein Ausbau bestehender Suiten. Kurze Übergabe.

## 0. Rahmen

- Worktree `..\ki-leitstand-bridge-dev`, Branch `bridge-dev`. **Zuerst `git merge main`.** Committen ja, pushen nie, nicht nach main mergen.
- Dateigrenzen: `bridge/**`, `tests/bridge/**`, `team/bw-bridge-p1-done.md`, Fragen in `team/bw-bridge-p1-questions.md` (dann Zug beenden).
- Verbindlich: `contracts/power-v1.md` v1.0, `contracts/cmd.schema.json` v1.1 (`power_hold`), `contracts/mqtt-v1.md` (Verbindung/Discovery/Verfügbarkeit). Vertrag nie selbst ändern.
- Die echte Bridge läuft als geplante Aufgabe: nicht anfassen. Tests mit `--dry-run`, eingebettetem Test-Broker, Fakes für Herdr, Strata, Eingabezeit, Sitzungsstatus, TCP-Tabelle, powercfg/Registry, Suspend und Lock. **Kein echter Standby, keine echte Sperre in Tests.**
- Keine neuen NuGet-Pakete ohne Frage. Keine echten IPs, MACs, Adapternamen in versionierten Dateien (Beispielwerte in `bridge.example.yaml` als Platzhalter).

## 1. Umfang

1. **Neues Projekt `bridge/src/HerdrBridge.Rules/`** (+ `tests/bridge/HerdrBridge.Rules.Tests/`, in die Solution). Es enthält in P1 **nur**: Validierung der Regel `herdr/config/power` (power-v1 §3) und der Aktion `power_hold` (§7). Reine Funktionen ohne I/O. Bestehende Prüfungen **nicht** umziehen (das ist P2). Negativtests mindestens: falsches `v`, unbekannte `policy`, `idle_min` 9/241/Kommazahl/String, unbekannter/doppelter Grund, 0 oder 5 Gründe, Zusatzfeld, > 512 Byte, `ts` > 5 min Zukunft, kaputtes JSON, `minutes` 45/-1/„60“.
2. **`power`-Modul in HerdrBridge** nach power-v1 §4–§9: Abo `herdr/config/power`, Zustand `herdr/state/power` + Discovery `sensor.pc_standby_status`, Blocker §5 (Leitstand-Agent ausgenommen; fehlende Quelle = Blocker), Ablauf §6 mit `power.suspend: false` als Standard (simuliert, Audit), `power_hold` über den bestehenden Kommandopfad (Allowlist um genau diese Aktion erweitern, Rate-Limit wie `local_ai_mode`), Selbstprüfung §8, Sperre nach Autologon §9. Win32 nur per P/Invoke (`GetLastInputInfo`, `SetSuspendState`, `AdjustTokenPrivileges`, `LockWorkStation`, WTS-Sitzungsstatus), keine Shell.
3. **Konfiguration** `power:` in `bridge.example.yaml` (alle Felder aus §6, `enabled: false`, `suspend: false`).
4. **Schicht 1 der Autologon-Sperre:** Skript `bridge/scripts/register-autologon-lock.ps1` (Stil wie `install-autostart.ps1`): Aufgabe `\ki-leitstand\sperre-nach-autologon`, Trigger „bei Anmeldung“ dieses Benutzers, Aktion sperrt nur, wenn `AutoAdminLogon` = 1 und Systemlaufzeit < 5 min (kleines PowerShell-Inline mit festem Text oder `-File` auf ein mitgeliefertes Skript; `LockWorkStation` über `rundll32.exe user32.dll,LockWorkStation` ist hier erlaubt, weil es Windows-Aufgabe ist, nicht Bridge). `-WhatIf`-Modus. Nicht selbst registrieren. Notiere, ob es ohne Admin geht (nur prüfen über die Doku / `-WhatIf`).
5. **Tests** für jede Zeile der Blocker-Tabelle, Ankündigung/Abbruch/Ausführung inkl. Regelwechsel während der Ankündigung, `regel: fehlt/ungueltig` → `wach_regel`, Sperre §9 (drei Bedingungen einzeln negativ).

## 2. Abnahme (Koordinator prüft)

- Alle Bridge-Tests grün (bisher 811), neue Tests grün.
- Keine Änderung außerhalb der Dateigrenzen; keine Änderung bestehender Testerwartungen.
- `HerdrBridge.Rules` ohne I/O-Abhängigkeiten.

## 3. Abschluss

Übergabe `team/bw-bridge-p1-done.md` (was, Tests, Abweichungen, offene Punkte, Antwort Admin-Frage Schicht 1), committen auf `bridge-dev`, Zug beenden.
