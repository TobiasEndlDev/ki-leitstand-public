# Phase 1 – Strata als verlässlicher lokaler Dienst

Stand: 28.10.2026 · Agent: Claude Code (Cloud) im Herdr-Workspace `ki-setup` · Netzdaten als Platzhalter, echte Werte in `local/umgebung.md`

**Kurzfassung:** Strata läuft jetzt mit **IQ2_XS und 64K Kontext**, ohne Bildeingabe, mit API-Key. Erreichbar ist es über Tailscale, aber **nur von der HA-IP** (Firewall-Sperr-Regel, per Handy-Test geprüft). Alle Zielwerte sind deutlich übertroffen: 8K-Prompt erste Ausgabe 2,0 s, Folgefrage 0,16 s, 150–175 Tokens/s. Mit geladenem Modell bleiben **mindestens 17,7 GB RAM** frei (60-Minuten-Messung). Unterwegs gab es eine Firewall-Lücke durch Tailscales eigene Regel. Sie ist gefunden, behoben und erneut getestet. Offen für Phase 2 ist nur der echte Zugriff HA → Strata.

---

## 1. Was wurde gemacht

| Bereich | Ergebnis |
|---|---|
| Speicherplatz | Tobias hat die Linux-Datenpartition in Laufwerk **D:** (3.195 GB NTFS) umgewandelt; Linux (`/`, Swap) bleibt, 130 GB frei für Linux |
| Modelldateien | `strata models move` → alle Modelle (93 GB) nach `<MODELLORDNER>`; Strata-Konfiguration folgt automatisch |
| Modell | **IQ2_XS** heruntergeladen (39 GB auf der Platte, der Plan schätzte 68 GB); Preset **`IQ2_XS 64K`**: Kontext 65.536, KV int8, MTP-Drafting, **Bilder aus**, `parallel` 1 |
| Rückfall | IQ3_S (Preset `IQ3_S 32K`) bleibt auf D: liegen |
| Netz | `--access tailscale`, Port <STRATA_PORT>, Key aus `STRATA_API_KEY` (`--api-key-env`) |
| Firewall (T3, von Tobias ausgeführt) | Gruppe `ki-leitstand`: 2 Erlaubnis-Regeln (nur Stratas `python.exe`, TCP <STRATA_PORT>, nur von `<HA_TS_IP>`, nur Karte Tailscale) + **1 Sperr-Regel** (TCP <STRATA_PORT> für alle Absender außer `<HA_TS_IP>`, alle Karten, IPv4+IPv6, jedes Programm). Skript: `local/t3-firewall.ps1` (nicht versioniert, enthält die echte IP) |
| Skripte | `bench/strata-bench.ps1` (TTFT, Tokens/s, Folgefrage, 2 gleichzeitige Anfragen), `bench/ram-watch.ps1` (RAM/Auslagerung über Zeit) |
| Vertrag | `contracts/strata-control.md`: Status/Start/Stopp, Endpunkte, Erkennung „beschäftigt/frei" für die Bridge |

---

## 2. Abnahme

| Kriterium | Status | Beleg |
|---|---|---|
| Anfrage ohne Key abgelehnt | ✓ | `/v1/models`, `/v1/chat/completions`, `/v1/messages`, `/metrics` → HTTP 401 (lokal und über `<PC_TS_IP>`) |
| Anfrage mit falschem Key abgelehnt | ✓ | `Authorization: Bearer falsch…` und `x-api-key: falsch…` → HTTP 401 |
| Mit Key OK | ✓ | Bearer und `x-api-key` → HTTP 200 |
| Von einem anderen LAN-Gerät keine Verbindung | ✓ | Android-Handy im WLAN, Tailscale aus: `http://<PC_LAN_IP>:<STRATA_PORT>/health` lädt nicht |
| Zusätzlich: anderes Tailscale-Gerät keine Verbindung | ✓ (nach Korrektur) | Android-Handy mit Tailscale: vor der Sperr-Regel **lud** `/health` (siehe §3, A3), danach nicht mehr |
| HA erreicht Strata | – offen | von HA aus über MCP nicht testbar → Phase 2 (REST-Sensor `binary_sensor.local_ai_online`) |
| 8K-Prompt erste Ausgabe ≤ 10 s | ✓ | **1,99 s** (7.802 Prompt-Tokens); Kontrolllauf mit Key 2,28 s |
| Folgefrage beginnt ≤ 2 s | ✓ | **0,155 s** (Prompt-Cache: 7.798 von 7.831 Tokens wiederverwendet) |
| Ausgabe ≥ 30 Tokens/s | ✓ | **150–175 tok/s** |
| Messwerte dokumentiert | ✓ | siehe §2.1 |
| ≥ 12 GB RAM frei unter typischer Last | ✓ | 60 min mit geladenem Modell, eine Claude-Code-Sitzung und normaler Desktop-Nutzung: **min. 17,71 GB**, Mittel 18,46 GB, max. 19,27 GB frei (`bench/ram-watch.ps1`) |
| Kein wachsendes Auslagern über 1 h | ✓ | Genutzte Auslagerungsdatei fiel von 63 auf 36 MB (Spitze 85 MB). Strata-Commit konstant 51,41 GB. Das Working Set von Strata sank von 34,8 auf 4,6 GB (Windows lagert ungenutzte, dateigestützte Modellseiten in den Standby-Speicher aus, kein Paging in die Auslagerungsdatei) |
| Keine ausgehenden Verbindungen | ✓ | Strata-Prozesse ohne Verbindungen außer Loopback-Listener, im Leerlauf und während einer 8K-Anfrage (Stichproben alle 0,5 s); im Server-Code keine Websuche; keine Desktop-App, kein `cloudflared` |
| Verhalten nach Neustart dokumentiert | ✓ | T9 = nur bei Bedarf → **manueller Start** (D16): `strata launch --preset "IQ2_XS 64K" --yes --no-tui`, ca. 15 s. Nach Tobias' PC-Neustart lief Strata nicht von selbst (kein Autostart bestätigt). Firewall-Regeln, Preset und Key bleiben über Neustarts erhalten |
| Leistungsaufnahme im Leerlauf | ✗ nicht messbar | Die Steckdose PC liefert derzeit keine Daten (Tobias). Nur Teilwert: GPU 11,5 W im Leerlauf laut Strata-Telemetrie |

### 2.1 Messwerte (`bench/strata-bench.ps1`, ohne Key, 28.10.2026 03:44)

| Prompt | Prompt-Tokens | Zeit bis zur ersten Ausgabe | Ausgabe | gesamt (256 Tokens) |
|---:|---:|---:|---:|---:|
| ~2K | 1.925 | 1,05 s | 171,8 tok/s | 2,53 s |
| ~8K | 7.802 | 1,99 s | 160,7 tok/s | 3,57 s |
| Folgefrage zu 8K | 7.830 | 0,16 s | 150,4 tok/s | 1,00 s |
| ~32K | 30.207 | 7,61 s | 174,5 tok/s | 9,07 s |

Zwei gleichzeitige ~2K-Anfragen: die erste bediente nach 1,34 s (fertig 2,85 s), die zweite wartete und begann nach 3,77 s (fertig 5,22 s). Das bestätigt „ein Request zur Zeit" (§3, §6.4).

Bezug Vorgängermodell IQ3_S/32K (Messung des Installations-Agenten): 8K-Prefill 2,5–2,6 s, 124–135 tok/s. IQ2_XS ist also gleich schnell oder schneller und belegt deutlich weniger RAM.

### 2.2 Speicher

| Zustand | RAM frei | VRAM |
|---|---|---|
| IQ3_S 32K, Bilder an (Phase 0) | 5,4 GB | 15,6 / 15,9 GiB |
| IQ2_XS 64K, Bilder aus, Leerlauf | 17,9 GB | 15,6 / 15,9 GiB |
| IQ2_XS 64K, während/nach Messung | 17,2–17,3 GB | 15,8 / 15,9 GiB |
| 60-min-Beobachtung (04:06–05:06) | min. 17,71 / Mittel 18,46 GB | 15,4–15,8 / 15,9 GiB |

Engine laut Telemetrie: Experten-Arena 33,8 GB RAM, Experten-Cache 9,2 GB VRAM, KV-Cache resident 32.768 Tokens.

---

## 3. Abweichungen vom Briefing

| # | Briefing | Ist | Begründung / Folge |
|---|---|---|---|
| A1 | Bindung an die Tailscale-Schnittstelle, falls unterstützt | `--access tailscale` bindet laut Strata-Code an **`0.0.0.0`** (alle Karten) | Absicherung liegt vollständig bei der Windows-Firewall → Sperr-Regel (A3) |
| A2 | Key nur in `STRATA_API_KEY` | Strata legt den Key **zusätzlich im Klartext** im Preset (`%APPDATA%\Strata\launch-presets\iq2_xs-64k.json`) und in der Startkonfiguration (`%LOCALAPPDATA%\Strata\launch\iq2_xs-64k.json`) ab | Verhalten von Strata 0.2.7; beide Dateien liegen im Benutzerprofil, also im selben Vertrauensbereich wie die Umgebungsvariable (B7). Agenten lesen diese Dateien nicht |
| A3 | Firewall „eingehend nur von der HA-IP" | Die von Tailscale angelegte Regel **„Tailscale-In"** erlaubt eingehend **alles** an die Tailscale-Adresse des PCs (Profile Domain/Privat, jedes Programm, jeder Port). Die Erlaubnis-Regel allein war wirkungslos, das Android-Handy erreichte `/health` | Gefunden durch Tobias' Handy-Test. Behoben mit einer **Sperr-Regel** (Vorrang vor allen Erlaubnis-Regeln): TCP <STRATA_PORT> für alle außer `<HA_TS_IP>`. „Tailscale-In" bleibt unverändert (Tailscale legt sie sonst neu an). Erneuter Test: lädt nicht ✓ |
| A4 | Key nie ausgeben | `strata launch` druckt die **ersten 10 Zeichen** des Keys (`API key xxxxxxxxxx••••`); beim ersten Start mit Key erschienen sie in der Agenten-Sitzung | Restsicherheit 54 Hex-Zeichen = 216 Bit, praktisch nicht zu erraten. Seitdem wird die Ausgabe vollständig maskiert; im Vertrag steht, dass die Bridge sie nicht loggt. Tobias kann den Key neu erzeugen (optional) |
| A5 | – | `/health` und die Web-Chat-Seite `/` antworten **ohne Key** (Status, Modellname; Chat-Anfragen selbst brauchen den Key) | Strata-Verhalten; durch die Firewall nur lokal und für HA erreichbar. Für die Bridge nützlich (Erreichbarkeit ohne Key) |
| A6 | Startgröße IQ2_XS, „Kontext zunächst 64K" | so umgesetzt; zusätzlich **Bilder aus** | spart RAM; Bildeingabe ist für HA und Leitstand nicht nötig (Kamerabilder bleiben ohnehin lokal/Frigate, Phase 7) |
| A7 | Autostart oder dokumentiert manuell | manuell (T9 = nur bei Bedarf) | D16; Start/Stopp aus HA kommt mit `select.local_ai_mode` (Phase 4) |
| A8 | – | Erlaubnis-Regel (2) hängt am Versionsordner `0.1.52` | Nach einem Strata-Update greift sie nicht mehr; die Sperr-Regel ist programmunabhängig und wirkt weiter (fail-closed). Ob HA nach einem Update noch durchkommt, hängt dann an Regel (1) und an „Tailscale-In" |

---

## 4. Neu entdeckte blinde Flecken

- **„Tailscale-In" öffnet den ganzen PC fürs Tailnet:** Jeder andere Dienst, der auf diesem PC an `0.0.0.0` lauscht, ist von allen Tailnet-Geräten erreichbar, nicht nur Strata. Für Strata ist das jetzt per Sperr-Regel geschlossen. Für künftige Dienste (z. B. die Bridge, falls sie je einen Port öffnet) gilt dasselbe Muster: immer eine eigene Sperr-Regel.
- **Strata ohne Key wäre im Tailnet offen:** Startet jemand Strata über die App oder ein anderes Preset mit `--access lan/tailscale --no-api-key`, schützt nur noch die Sperr-Regel (Port <STRATA_PORT>). Ein anderer Port wäre über „Tailscale-In" offen.
- **Speicherzusage (Commit) nahe am Limit:** Mit geladenem Modell lag der Commit bei 64,1–65,9 GB, das Limit bei 67,6 GB, also nur 1,7 GB Reserve. Freier RAM ist reichlich da, aber Windows muss die automatisch verwaltete Auslagerungsdatei (derzeit 5,1 GB, nach `powercfg /h off` geschrumpft) vergrößern, wenn ein großes Programm dazukommt. Das geht automatisch, kann aber kurz ruckeln. Läuft die Platte C: voll, schlagen Speicheranforderungen fehl. Optionale Abhilfe (Admin): feste Auslagerungsdatei, z. B. 16 GB. Nicht nötig für die Abnahme.
- **Strata hält die letzten Anfragen im Speicher** (Metadaten in `/metrics`, Antworten bis 256 KB pro Anfrage im Request-Protokoll, abrufbar mit Key über `strata logs`). Hausdaten aus HA-Anfragen liegen damit zeitweise im Strata-Prozess, nur lokal und mit Key lesbar.

---

## 5. Aufgaben für Tobias vor Phase 2

| # | Aufgabe |
|---|---|
| T6 (Teil 2) | Key in HA eintragen: `/config/secrets.yaml` → `strata_api_key: <Key aus dem Passwortmanager>` (Anleitung `ANLEITUNG-START.md` C6). Erst, wenn der Agent in Phase 2 dazu auffordert |
| T7 | Expose-Liste bestätigen (Vorschlag kommt in Phase 2) |
| optional | Key neu erzeugen wegen A4 (dann Strata einmal mit `--api-key-env` neu starten, Befehl im Vertrag) |
| Hinweis | Strata nach jedem PC-Start manuell starten: `strata launch --preset "IQ2_XS 64K" --yes --no-tui` (bzw. ab Phase 4 aus HA) |

---

## 6. Git

- Commit „Phase 1: Strata IQ2_XS 64K, Benchmark, Steuerungsvertrag, Bericht“ (lokal, **nicht gepusht**, wartet auf Freigabe).
- Neu: `bench/strata-bench.ps1`, `bench/ram-watch.ps1`, `contracts/strata-control.md`, `phase-reports/phase1.md`.
- Nicht versioniert: `bench/results/` (Rohdaten), `local/` (echte IPs, Firewall-Skript, Partitionsanleitung).
- gitleaks-Pre-Commit-Hook lief ohne Fund; Verlaufs-Scan nach dem Commit ohne Fund.
