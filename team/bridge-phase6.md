# Auftrag Bridge-Entwickler – Phase 6 (Secret-Sperre, Maskierung)

Von: Koordinator · Stand: 30.10.2026 · Rolle: Prompt **P3**. Tobias schläft, das Kontingent ist knapp: **zielgerichtet, kurze Rückmeldungen, fokussierte Tests.**

## 0. Rahmen (wie Phase 5)

- Worktree `..\ki-leitstand-bridge-dev`, Branch `bridge-dev`. **Zuerst `git merge main`.** Committen ja, pushen nie.
- Dateigrenzen: `bridge/`, `tests/bridge/`, `tests/secret-guard-cases.md`, `team/bridge-phase6-done.md`, Fragen in `team/bridge-phase6-questions.md`.
- Verbindlich: `contracts/secret-guard.md` v1.0, `AI-ROUTING.md`. Unklarheiten → Frage-Datei, Zug beenden.
- **Keine echten Secrets, auch keine echt aussehenden Literale im Repo.** Fake-Secrets in Tests zur Laufzeit zusammensetzen (z. B. `"gh" + "p_" + new string('a', 36)`), damit gitleaks nicht anschlägt. `.gitleaks.toml` nicht ändern. In `tests/secret-guard-cases.md` die Fälle nur beschreiben („GitHub-Token, 40 Zeichen“), nie ausschreiben.
- `%USERPROFILE%\.claude\settings.json` nicht ändern. Registrierung nur als Skript liefern, **nicht ausführen**.
- Nie gegen echte Agenten testen. Live-Test nur in einer eigenen Herdr-Test-Session mit einem Test-Claude in einem leeren Testordner, Hook nur in dessen projektlokaler `.claude/settings.json`. Kurz halten (wenige Züge), danach Ordner und Session löschen.

## 1. Umfang

1. **Muster-Bibliothek** (gemeinsam für beide Exes) nach §3: Standardmuster, Musterdatei mit Vorrang, Platzhalter- und Erwähnungs-Ausnahmen. Wenn sinnvoll, die Secret-Erkennung aus dem RiskClassifier wiederverwenden, ohne dessen Verhalten zu ändern.
2. **`herdr-secret-guard`** nach §1, inklusive Live-Prüfung des Block-Formats für `UserPromptSubmit` an Claude Code 2.1.292.
3. **`herdr-mask`** nach §2.
4. **`bridge/scripts/register-secret-guard.ps1`** (+ `-Unregister`) nach §1. **Nicht ausführen.** `install-autostart.ps1 -Update` soll beide neuen Exes mit installieren.
5. **JobCatalog:** `route` ∈ {`local`,`cloud`}, `data_class` ∈ {`grün`,`gelb`,`rot`}, `cloud`+`rot` → Job nicht verfügbar (Log-Warnung). Falls schon so: nur Test ergänzen.
6. **Tests:** `tests/secret-guard-cases.md` mit **5 Secret-Fällen** (müssen blockieren) und **10 normalen Prompts** (dürfen nicht blockieren, darunter Erwähnungen wie „das Passwort steht in secrets.yaml“, Platzhalter `<TOKEN>`, Code mit `password = os.environ[...]`, eine IP-freie HA-Frage) und je einem Unit-Test dazu. Dazu Tests für `herdr-mask` (IP, Token, Zuordnungsdatei).

## 2. Abschluss

Kurze Übergabe `team/bridge-phase6-done.md` (was, Tests, Live-Beleg, Abweichungen). Committen, Zug beenden.
