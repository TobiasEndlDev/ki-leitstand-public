# Testfälle Secret-Sperre (contracts/secret-guard.md §4)

Alle Secrets sind **Fake** und werden erst im Test zur Laufzeit zusammengesetzt (`tests/bridge/HerdrBridge.Tests/Phase6Tests.cs`,
`SecretCases`/`NormalCases`). Hier stehen sie nur beschrieben, nie ausgeschrieben. Je Fall ein Unit-Test (Theorie-Zeile).

## Muss blockieren (5)

| # | Fall | Beschreibung |
|---|---|---|
| S1 | GitHub-Token | „mein Token ist …“ + `ghp_`-Präfix und 36 Zeichen |
| S2 | Anthropic-Key | Satz mit `sk-ant-api03-` und 40 Zeichen |
| S3 | Privater Schlüssel | OpenSSH-Block `-----BEGIN … PRIVATE KEY-----` … `-----END …-----` |
| S4 | HA-Langzeit-Token | JWT (`eyJ…`.`eyJ…`.Signatur, 43 Zeichen) in einer curl-Zeile |
| S5 | Passwort als Wert | „mqtt password: “ + 12-stelliges Kennwort mit Ziffern und Sonderzeichen |

## Darf nicht blockieren (10)

| # | Fall |
|---|---|
| N1 | „Das Passwort steht in secrets.yaml, bitte nicht anfassen.“ (Erwähnung) |
| N2 | Platzhalter: „Ersetze den Wert durch `<TOKEN>` …“ |
| N3 | Code: `password = os.environ["DB_PASSWORD"]` |
| N4 | HA-Frage ohne IP: „Welche Automationen schalten das Licht im Bad, wenn die Lüftung läuft?“ |
| N5 | „Setz STRATA_API_KEY als Benutzervariable.“ (Name ohne Wert) |
| N6 | Platzhalter-Variable: `token: ${HA_TOKEN}` |
| N7 | „scikit-learn bzw. sk-learn importieren“ (kurzes `sk-`) |
| N8 | Konfiguration `max_tokens: 40960` |
| N9 | Code: `api_key = config.api_key` |
| N10 | „Lies .credentials.json nicht, das Passwort dort ist `********`.“ (Erwähnung + Sternchen) |

Ergebnis (Unit-Tests): 5/5 blockiert, 0/10 blockiert.
