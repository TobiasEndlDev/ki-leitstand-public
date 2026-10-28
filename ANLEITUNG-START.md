# Startanleitung – Lokale KI & Agenten-Leitstand

Für Tobias · Stand 28.10.2026 · gehört zu `briefing-lokale-ki-v1.md` und `prompts-lokale-ki-v1.md`

**So liest du das:** Arbeite die Schritte von oben nach unten ab. Alles in grauen Kästen kannst du 1:1 kopieren. Wo `<…>` steht, setzt du deinen eigenen Wert ein. Wenn etwas anders aussieht als beschrieben: anhalten, nicht improvisieren – Screenshot oder Text hier in den Chat (ohne Keys/Passwörter).

---

## Teil A – Vorbereitung (einmalig, ca. 30 Minuten)

### A1. Strata-Installation fertig werden lassen

1. Lass den Claude-Code-Agenten, der gerade Strata installiert, fertig arbeiten. In der Herdr-Seitenleiste steht er dann auf `done` oder `idle`.
2. Danach in dessen Fenster `/exit` eingeben und Enter. So arbeiten später nicht zwei Agenten gleichzeitig.

### A2. Prüfen, dass Claude Code weiter die Cloud nutzt

Strata kann Claude Code auf das lokale Modell umbiegen. Für den Aufbau brauchst du aber das Cloud-Modell.

1. Terminal öffnen: Windows-Taste, „Terminal" tippen, Enter. **Nicht** in Herdr.
2. Diese zwei Befehle einfügen:

   ```powershell
   [Environment]::GetEnvironmentVariable('ANTHROPIC_BASE_URL','User')
   Select-String -Path "$HOME\.claude\settings.json" -Pattern "ANTHROPIC_BASE_URL"
   ```

3. **Beide geben nichts aus → gut, weiter mit A3.**
4. Kommt irgendeine Ausgabe: nicht weitermachen. Die Ausgabe hier in den Chat kopieren (Keys vorher unkenntlich machen) – wir räumen das gemeinsam auf.

### A3. Projektordner anlegen und Dateien hineinlegen

1. Im selben Terminal:

   ```powershell
   New-Item -ItemType Directory -Force "$HOME\Projekte\ki-leitstand"
   explorer "$HOME\Projekte\ki-leitstand"
   ```

   Es öffnet sich der leere Ordner. (Hast du deine Projekte woanders, nimm überall in dieser Anleitung deinen Pfad statt `$HOME\Projekte\ki-leitstand`.)
2. Die drei Dateien aus dem Chat herunterladen und in diesen Ordner ziehen:
   - `briefing-lokale-ki-v1.md`
   - `prompts-lokale-ki-v1.md`
   - `ANLEITUNG-START.md`
3. Namen kontrollieren: Steht irgendwo „(1)" im Dateinamen, umbenennen, damit die Namen exakt wie oben sind.

### A4. Privates GitHub-Repo anlegen

1. Im Browser `https://github.com/new` öffnen.
2. **Repository name:** `ki-leitstand`
3. **Private** anklicken. ← wichtig
4. **Nichts** ankreuzen: kein README, keine .gitignore, keine Lizenz.
5. **Create repository** klicken.
6. Auf der nächsten Seite die HTTPS-Adresse kopieren, sie sieht so aus: `https://github.com/<dein-name>/ki-leitstand.git`. Irgendwo notieren – du brauchst sie in C3.

### A5. Werkzeuge prüfen und installieren

Im Terminal (nicht in Herdr):

```powershell
git --version
winget install --id Gitleaks.Gitleaks -e
herdr integration install claude
herdr integration status
```

- `git --version` muss eine Version zeigen (du hast schon gepusht, das passt).
- `winget` installiert **gitleaks**: Das prüft vor jedem Commit, dass keine Keys oder IPs ins Repo rutschen. Meldet winget „kein Paket gefunden": `winget search gitleaks` eingeben und die angezeigte ID statt `Gitleaks.Gitleaks` verwenden.
- `herdr integration install claude` verbindet Herdr und Claude Code besser (Sitzungen lassen sich nach einem Neustart fortsetzen). `status` sollte „claude" als installiert zeigen.

### A6. Sicherheitsregeln für Claude Code im Projektordner anlegen

Claude Code startet automatisch im **Auto-Modus** (unten steht `auto mode on`). Dort prüft ein zweites Modell jede Aktion, statt dich zu fragen. Das ist für lange Aufbau-Phasen gut. Ein `git push` ins eigene Repo würde der Auto-Modus aber ohne Rückfrage durchlassen. Diese Regeln sorgen dafür, dass Claude Code bei Push, Remote-Änderung und Programminstallation **immer** fragt – egal in welchem Modus.

Im Terminal (nicht in Herdr) alles auf einmal einfügen:

```powershell
$dir = "$HOME\Projekte\ki-leitstand\.claude"
New-Item -ItemType Directory -Force $dir | Out-Null
$json = @'
{
  "permissions": {
    "ask": [
      "Bash(git push *)",
      "PowerShell(git push *)",
      "Bash(git remote *)",
      "PowerShell(git remote *)",
      "Bash(winget *)",
      "PowerShell(winget *)"
    ]
  }
}
'@
[IO.File]::WriteAllText("$dir\settings.json", $json)
Get-Content "$dir\settings.json"
```

Die letzte Zeile zeigt die Datei zur Kontrolle an. Sie wird mit ins Repo übernommen, damit die Regeln auch für das Agententeam gelten.

### A7. Herdr einmal neu starten

Damit Herdr die neu installierten Programme (strata, gitleaks) findet. **Nur machen, wenn gerade kein Agent arbeitet** – dieser Befehl beendet alle Panes.

```powershell
herdr server stop
```

Dann das Terminal-Fenster schließen, ein neues öffnen und eingeben:

```powershell
herdr
```

---

## Teil B – Herdr in 2 Minuten

| Begriff | Bedeutung |
|---|---|
| **Workspace** | ein Projekt, in der Seitenleiste links oben |
| **Tab** | eine Ansicht innerhalb eines Workspace |
| **Pane** | ein Terminal-Feld; darin läuft z. B. Claude Code |
| **Agenten-Liste** | links unten; zeigt jeden Agenten mit Zustand |

**Zustände in der Agenten-Liste**

- `working` – arbeitet, nichts zu tun.
- `blocked` – **wartet auf dich** (Frage oder Freigabe). Draufklicken, lesen, antworten.
- `done` – fertig, du hast es noch nicht angesehen.
- `idle` – wartet auf den nächsten Auftrag.

**Bedienung**

- Maus: Klick auf Workspace/Pane/Agent springt hin. Rechtsklick öffnet ein Menü (teilen, neuer Tab).
- Tastatur: erst `Strg+B` drücken und loslassen, dann:
  - `Shift+N` neuer Workspace
  - `c` neuer Tab
  - `v` Pane rechts daneben teilen, `-` Pane darunter teilen
  - `q` abkoppeln (alles läuft weiter)
- **Fenster schließen beendet nichts.** Agenten laufen im Hintergrund weiter. Zurück kommst du mit `herdr` in einem neuen Terminal.
- `herdr server stop` beendet **alles**, also nur im Notfall oder wenn kein Agent arbeitet.

**Modus von Claude Code (nicht Herdr)**

Herdr selbst hat keinen Modus. Die Anzeige `auto mode on` gehört zu Claude Code, das im Pane läuft. Mit `Shift+Tab` wechselst du den Modus:

| Anzeige | Wann verwenden |
|---|---|
| `auto mode on` | **Standard für alle Aufbau-Agenten.** So lassen. |
| `manual mode on` | Wenn du jeden einzelnen Schritt selbst bestätigen willst, z. B. weil dir etwas komisch vorkommt. |
| `accept edits on` / `plan mode on` | Brauchst du für dieses Projekt nicht. |
| `bypass permissions on` | **Nie.** Schaltet alle Prüfungen ab. |

Der lokale Leitstand (Phase 5) startet über sein Skript in einem eigenen, gesperrten Modus (`don't ask on`). Den nicht umstellen.

---

## Teil C – Phasen 0 bis 2 (ein Agent)

### C1. Workspace anlegen

In einem Herdr-Pane:

```powershell
herdr workspace create --cwd "$HOME\Projekte\ki-leitstand" --label ki-setup
```

Dann links in der Seitenleiste auf **ki-setup** klicken.

*Falls der Befehl einen Fehler zeigt:* `Strg+B`, dann `Shift+N` drücken, im neuen Workspace `cd "$HOME\Projekte\ki-leitstand"` eingeben. Der Name des Workspace ist dann egal.

### C2. Kontrolle, dass du im richtigen Ordner bist

```powershell
Get-ChildItem
```

Du musst die drei `.md`-Dateien sehen. Wenn nicht: zurück zu A3.

### C3. Agent starten

```powershell
claude
```

Dann diese Nachricht schicken (GitHub-Adresse aus A4 einsetzen):

```text
Lies prompts-lokale-ki-v1.md und führe Prompt P1 aus. Die GitHub-Adresse für das Repo ist: https://github.com/<dein-name>/ki-leitstand.git
```

Den Prompt-Text musst du nicht abtippen – der Agent liest ihn selbst aus der Datei.

### C4. Rückfragen von Claude Code beantworten

Im Auto-Modus fragt Claude Code selten: bei Push, Remote-Änderung und Installationen (Regeln aus A6) und wenn der Prüfer eine Aktion nicht durchlässt. Vor der ersten HA-Änderung einer Phase zeigt dir der Agent außerdem eine Änderungsliste und wartet auf dein `OK`. Kommt eine Rückfrage, gilt diese Faustregel:

| Der Agent will … | Deine Antwort |
|---|---|
| lesen, anzeigen, Status abfragen | Ja – darf auch „immer" sein |
| Dateien im Ordner `ki-leitstand` anlegen/ändern | Ja (einmal) |
| `git commit` | Ja (einmal) |
| `git push` | **Nur nach deiner Phasenfreigabe**, dann Ja (einmal) |
| etwas installieren | Ja (einmal), wenn es im Briefing steht (z. B. gitleaks) – sonst nachfragen |
| in HA etwas ändern | Ja (einmal), wenn vorher ein Backup gemacht wurde |
| Firewall, Admin, Löschen außerhalb des Ordners, Systemeinstellungen | **Nein** – der Agent soll dir den Befehl geben |

Niemals „Ja, nicht mehr fragen" für Push, Installieren, Löschen oder HA-Änderungen.

### C5. Ende jeder Phase

Der Agent hält von selbst an und schreibt einen Bericht nach `phase-reports/`. Dann:

1. Bericht lesen. Steht unter „Aufgaben für Tobias" etwas: erledigen (siehe C6).
2. Passt alles, antwortest du:

   ```text
   Phase 0 freigegeben. Push.
   ```

   (Zahl anpassen.) Der Agent pusht dann ins private Repo. Beim allerersten Push öffnet sich eventuell ein GitHub-Anmeldefenster im Browser – anmelden und bestätigen.
3. Passt etwas nicht: `Phase 0: Korrektur – <was nicht passt>`.

### C6. Was du in den Phasen selbst tust

Der Agent fordert dich jeweils dazu auf. Hier die Kurzanleitungen:

**Phase 1 – Strata-Key anlegen (T6).** In einem **normalen Terminal außerhalb von Herdr** (Agenten können Herdr-Panes mitlesen):

```powershell
$b = New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
$key = -join ($b | ForEach-Object { $_.ToString('x2') })
[Environment]::SetEnvironmentVariable('STRATA_API_KEY', $key, 'User')
$key | Set-Clipboard
```

Jetzt ist der Key in der Zwischenablage. In deinen Passwortmanager einfügen (Eintrag „Strata API-Key"). Danach:

```powershell
Set-Clipboard -Value " "
Remove-Variable key, b
```

Den Key **nie** in den Chat oder in Claude Code einfügen.

**Phase 1 – Firewall-Regel (T3).** Der Agent gibt dir einen fertigen Befehl. Startmenü rechtsklicken → **Terminal (Administrator)** → Befehl einfügen → Enter.

**Phase 1/3 – Tailscale (T4).** Hast du in der Tailscale-Verwaltung nie Zugriffsregeln geändert, ist alles erlaubt und du musst nichts tun. Der Agent sagt dir, falls doch.

**Phase 2 – HA-Update (T2), falls der Agent meldet „HA zu alt":**

1. HA → Einstellungen → System → Backups → Backup jetzt erstellen.
2. HA → Einstellungen → System → Updates → Home Assistant Core aktualisieren.
3. Dem Agenten schreiben: `HA ist aktualisiert.`

**Phase 2 – Key in HA eintragen (T6).**

1. In HA den Datei-Editor öffnen (File editor bzw. Studio Code Server) und `/config/secrets.yaml` öffnen.
2. Neue Zeile am Ende: `strata_api_key: ` und dahinter den Key aus dem Passwortmanager einfügen.
3. Speichern. Dem Agenten schreiben: `secrets.yaml ist eingetragen.`

**Phase 2 – Expose-Liste (T7).** Der Agent zeigt dir eine Liste, welche Geräte der Haus-Agent steuern darf. Streich, was nicht soll. Schlösser, Kameras, Fenster-/Türantriebe und Akku-Steuerung stehen ohnehin nie drauf.

**Phase 2 – ausprobieren.** In der HA-App unten auf Assist → oben den Assistenten **„Zuhause"** wählen → z. B. „Ist es im Wohnzimmer zu warm?"

---

## Teil D – Phasen 3 bis 6 (Agententeam)

### D1. Umsteigen

1. Im Workspace **ki-setup** im Claude-Fenster `/exit` eingeben.
2. Neuen Workspace anlegen und hinklicken:

   ```powershell
   herdr workspace create --cwd "$HOME\Projekte\ki-leitstand" --label ki-leitstand-bau
   ```

3. Dort `claude` starten und schicken:

   ```text
   Du bist der Koordinator. Lies prompts-lokale-ki-v1.md und führe Prompt P2 aus.
   ```

### D2. Was dann passiert

- Der Koordinator zeigt dir zuerst den MQTT-Vertrag. Durchlesen, dann `Vertrag ok.` schreiben.
- Danach startet er selbst weitere Agenten in neuen Panes. In der Agenten-Liste siehst du dann drei Einträge im Workspace.
- **Du sprichst nur mit dem Koordinator.** Steht ein anderer Agent auf `blocked`: draufklicken, lesen. Ist es eine Werkzeug-Freigabe, entscheidest du nach der Tabelle in C4. Ist es eine inhaltliche Frage: zum Koordinator wechseln und schreiben `Agent <Name> fragt: … – bitte klären.`
- Phasenende wie in C5: Bericht lesen, `Phase 3 freigegeben. Push.`

### D3. Aufgaben in diesen Phasen

- **Phase 3 – Mosquitto-Benutzer (T5):** Der Agent liefert dir die Schritte und die ACL-Vorlage.
- **Phase 4 – Handys testen (T10):** Du bekommst eine Test-Freigabe aufs Android-Handy und aufs iPhone. Auf beiden einmal tippen; am iPhone muss es nach dem Entsperren fragen.
- **Phase 4 – Aufträge festlegen (T8):** 3–5 Aufträge für den Katalog, z. B. „HA-Konfiguration prüfen (nur lesen)", „Lagebericht jetzt".
- **Phase 5 – Leitstand starten:** Wenn der Koordinator dich dazu auffordert:

  ```powershell
  herdr workspace create --cwd "$HOME\Projekte\ki-leitstand\leitstand" --label leitstand
  ```

  In den Workspace **leitstand** klicken, dann:

  ```powershell
  powershell -ExecutionPolicy Bypass -File .\start-leitstand.ps1
  ```

  Ab jetzt läuft dort Claude Code mit dem **lokalen** Modell. Prüfen: Während der Leitstand antwortet, zeigt in einem anderen Pane `strata monitor --url http://127.0.0.1:8080` Last.

---

## Teil E – Spickzettel: Sätze für die Agenten

| Situation | Schreib |
|---|---|
| Phase passt | `Phase <N> freigegeben. Push.` |
| Phase passt nicht | `Phase <N>: Korrektur – <was>` |
| Agent soll sofort aufhören | `Stopp. Nichts mehr ändern, Stand berichten.` |
| Du willst erst verstehen | `Erklär mir in 5 Sätzen, was du als Nächstes vorhast, bevor du es tust.` |
| Du hast eine Aufgabe erledigt | `<Aufgabe> ist erledigt.` |
| Etwas ist dir zu riskant | `Das nicht. Schlag mir einen Weg vor, bei dem ich den Schritt selbst mache.` |

---

## Teil F – Wenn etwas schiefgeht

| Problem | Lösung |
|---|---|
| Agent dreht sich im Kreis oder macht Unsinn | Im Pane `Esc` drücken (unterbricht Claude Code), dann `Stopp. Nichts mehr ändern, Stand berichten.` |
| Herdr-Fenster versehentlich zu | Neues Terminal, `herdr` – alles ist noch da. |
| PC neu gestartet | Terminal, `herdr`. Ist eine Claude-Sitzung weg: im Pane `claude --resume` und die passende Sitzung auswählen. |
| Strata belegt zu viel RAM, PC wird zäh | `strata launch --stop` – der Haus-Agent fällt dann auf die normalen HA-Befehle zurück. |
| Key oder Passwort im Chat/Repo gelandet | Nicht löschen-und-hoffen: Key neu erzeugen (C6, Phase 1), in HA `secrets.yaml` austauschen, dem Agenten Bescheid geben. |
| Der Commit wird abgelehnt („Secret-Scan hat angeschlagen") | Das ist Absicht. Dem Agenten schreiben: `Secret-Scan schlägt an – Fund prüfen und durch Platzhalter ersetzen.` |
| Du weißt nicht weiter | Bericht oder Fehlermeldung hier in den Chat kopieren (ohne Keys). |

---

## Was du nie tun solltest

- Das GitHub-Repo auf **Public** stellen.
- Den Strata-Key in einen Chat, in Claude Code oder in eine Datei im Repo einfügen.
- „Nicht mehr fragen" für Push, Installieren, Löschen oder HA-Änderungen wählen.
- `ANTHROPIC_BASE_URL` global setzen – sonst arbeiten alle Agenten mit dem lokalen Modell.
- Claude Code auf `bypass permissions` stellen oder mit `--dangerously-skip-permissions` starten.
- Die Datei `ki-leitstand\.claude\settings.json` aus A6 löschen oder die Regeln entfernen.
- `herdr server stop`, während ein Agent arbeitet.
