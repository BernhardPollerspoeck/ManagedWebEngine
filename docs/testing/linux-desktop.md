# Prüfliste: Linux-Desktop im Alltag (#1461)

Diese Liste prüft in wenigen Minuten, ob die Demo auf einem Linux-Desktop im Alltag funktioniert: X11 und Wayland, Skalierung, IME, Zwischenablage, Drag-and-drop, flüssiges Scrollen und Tippen.

## Annahme zu Wayland

Die Demo läuft auf Avalonia 12.1.3, und das hat kein Wayland-Backend. Unter Wayland läuft die Demo deshalb über XWayland, also als X11-Fenster. Die Demo zeigt das so an: **"Wayland (über XWayland)"**. Fehlt unter Wayland die Variable `DISPLAY` (kein XWayland), steht dort "Wayland (ohne XWayland: DISPLAY fehlt)"; dann startet die Demo nicht. Natives Wayland ist nicht Teil dieser Prüfung.

## Vorbereitung

1. Linux-Bundle der Demo entpacken und `ManagedWebEngine.Host.Demo` starten. Die Startseite öffnet sich.
2. Auf der Startseite "Linux check" öffnen (Abschnitt "Check the Linux desktop"). Die Seite funktioniert ohne Netz.
3. Oben auf der Seite stehen der **Sitzungstyp**, die drei Variablen (`XDG_SESSION_TYPE`, `WAYLAND_DISPLAY`, `DISPLAY`), die **Skalierung des Fensters (RenderScaling)**, der **devicePixelRatio** und die **Fenstergröße**. Dieselbe Zeile steht im Protokoll `~/.local/share/ManagedWebEngine/mwe-demo.log` (Zeile "Sitzung: …"). Die Seite zeigt den Sitzungstyp nur, wenn sie über die Startseite oder die Adressleiste geöffnet wurde.
4. Für den Bericht jeder Kombination: Screenshot der Prüfseite (ganzes Fenster) machen und im Feld "Screenshot" der Tabelle unten ablegen (Dateiname oder Link).

## Kombinationen

Jede Zeile ist ein Durchlauf der Abschnitte A bis G.

| Nr. | Desktop | Sitzung | Eingabemethode | Skalierung | Ergebnis | Screenshot |
|-----|---------|---------|----------------|------------|----------|------------|
| 1 | GNOME | Wayland | IBus | 100 % | | |
| 2 | GNOME | Wayland | IBus | 125 % | | |
| 3 | GNOME | Wayland | IBus | 150 % | | |
| 4 | GNOME | Wayland | IBus | 200 % | | |
| 5 | GNOME | X11 | IBus | 100 % | | |
| 6 | GNOME | X11 | IBus | 125 % | | |
| 7 | GNOME | X11 | IBus | 150 % | | |
| 8 | GNOME | X11 | IBus | 200 % | | |
| 9 | KDE | Wayland | Fcitx5 | 100 % | | |
| 10 | KDE | Wayland | Fcitx5 | 125 % | | |
| 11 | KDE | Wayland | Fcitx5 | 150 % | | |
| 12 | KDE | Wayland | Fcitx5 | 200 % | | |
| 13 | KDE | X11 | Fcitx5 | 100 % | | |
| 14 | KDE | X11 | Fcitx5 | 125 % | | |
| 15 | KDE | X11 | Fcitx5 | 150 % | | |
| 16 | KDE | X11 | Fcitx5 | 200 % | | |
| 17 | GNOME | Wayland und X11 | Fcitx5 | 100 % | | |
| 18 | KDE | Wayland und X11 | IBus | 100 % | | |

Die Zeilen 17 und 18 prüfen die jeweils andere Eingabemethode einmal je Desktop; mehr ist dafür nicht nötig. Die Skalierung stellt man in den Anzeigeeinstellungen des Desktops ein (bei GNOME unter Wayland 100 %, 200 % und, wenn aktiviert, die gebrochenen Stufen; bei KDE unter "Anzeige und Monitor"). Nach jeder Änderung die Demo neu starten.

## Prüfpunkte

Notieren Sie je Punkt in der Spalte "Ergebnis" der Kombination: **ok**, **Abweichung** (mit Beschreibung) oder **nicht prüfbar**.

### A. Sitzung und Skalierung

| Prüfung | Erwartetes Ergebnis |
|---------|--------------------|
| Sitzungstyp oben auf der Seite | Unter X11 "X11", unter Wayland "Wayland (über XWayland)". |
| Skalierung des Fensters | Entspricht der eingestellten Skalierung (1, 1.25, 1.5 oder 2). |
| devicePixelRatio | Gleich der Skalierung des Fensters (bei Zoom 100 % der Demo). |
| Fenstergröße ändern | Die Anzeige der Fenstergröße folgt beim Ziehen des Fensterrands. |
| Schärfe | Text und Linien sind bei jeder Stufe scharf, nicht verschwommen und nicht zu klein oder zu groß. |
| Im Protokoll | Zeile "Sitzung: …" mit demselben Sitzungstyp und `RenderScaling`. |

### B. Eingabe (IME)

| Prüfung | Erwartetes Ergebnis |
|---------|--------------------|
| Im Textfeld mit der Eingabemethode (IBus oder Fcitx5) eine Komposition beginnen (zum Beispiel Japanisch "nihon" oder Pinyin "ni") | Die Komposition erscheint unterstrichen im Feld, das Kandidatenfenster der Eingabemethode steht direkt am Cursor und nicht verschoben, auch bei 125 %, 150 % und 200 %. |
| Kandidaten wählen und bestätigen | Der Text steht im Feld, die Komposition ist beendet. Im Kasten darunter stehen `compositionstart`, `compositionupdate` und `compositionend`. |
| Komposition mit Esc abbrechen | Der unterstrichene Text verschwindet, nichts bleibt im Feld. |
| Dasselbe im bearbeitbaren Bereich (contenteditable) | Wie im Textfeld. |
| Tottasten (zum Beispiel `´` und `e`) bzw. Umlaute tippen | Das richtige Zeichen steht im Feld. |
| Schnell tippen (ein Satz ohne Pause) | Kein Zeichen geht verloren, kein merkliches Nachlaufen. |

### C. Zwischenablage

| Prüfung | Erwartetes Ergebnis |
|---------|--------------------|
| Text im Feld "Text zum Kopieren" markieren, Strg+C, in einem anderen Programm einfügen | Der Text steht dort. |
| Schaltfläche "Text kopieren", in einem anderen Programm einfügen | Der Text steht dort; die Seite meldet "Text kopiert." |
| Schaltfläche "HTML kopieren", in ein Programm mit Formatierung einfügen (zum Beispiel einen Mail-Editor) | Fett, kursiv und der Link bleiben erhalten; in einem Texteditor kommt der reine Text. |
| Text aus einem anderen Programm kopieren und in "Hier einfügen" einfügen (Strg+V) | Unter "Typen" steht `text/plain`, der Text steht darunter. |
| Formatierten Text (HTML) aus einem Browser oder Textverarbeitung kopieren und einfügen | Unter "Typen" steht auch `text/html`, im Ergebnis steht ein HTML-Fragment. |
| Ein Bild kopieren (Screenshot-Werkzeug oder Rechtsklick auf ein Bild im Browser) und einfügen | Unter "Datei" steht ein `image/png` mit Größe, die Seite zeigt das Bild darunter. |
| Zwischen Demo und anderem Programm in beide Richtungen | Beides funktioniert, auch unter Wayland (über XWayland). |

### D. Drag-and-drop

| Prüfung | Erwartetes Ergebnis |
|---------|--------------------|
| Eine Datei aus dem Dateimanager auf die Ablagefläche ziehen | Der Rand wird blau, solange man darüber ist. Nach dem Loslassen stehen Name, Typ und Größe der Datei im Ergebnis. |
| Mehrere Dateien auf einmal | Jede steht mit einer Zeile da. |
| Markierten Text aus einem anderen Programm auf die Ablagefläche ziehen | Im Ergebnis steht der Text. |
| Einen Link aus dem Browser auf die Ablagefläche ziehen | Im Ergebnis steht die Adresse. |
| Treffer bei 125 %, 150 % und 200 % | Die Ablagefläche reagiert dort, wo sie auf dem Bildschirm liegt (kein Versatz). |

### E. Scrollen

| Prüfung | Erwartetes Ergebnis |
|---------|--------------------|
| Mausrad über der Seite | Die Seite scrollt gleichmäßig, ohne Sprünge. |
| Touchpad (Zwei-Finger-Wischen), falls vorhanden | Die Seite folgt dem Finger flüssig, auch langsam; Trägheit ist in Ordnung, Ruckeln nicht. |
| Lange Liste scrollen | Die Zahl "Lange Liste: n px" wächst mit; Zeilen erscheinen ohne weiße Flächen. |
| Verschachtelte Scroller: Rad über dem inneren Bereich | Zuerst scrollt der innere Bereich; am Ende scrollt der äußere weiter. |
| Scrollleiste ziehen | Der Bereich folgt dem Griff genau. |
| Bei 200 % | Dasselbe wie bei 100 %, ohne spürbar mehr Ruckeln. |

### F. Tippen

| Prüfung | Erwartetes Ergebnis |
|---------|--------------------|
| Im Textfeld und im bearbeitbaren Bereich schreiben, Pfeiltasten, Pos1, Ende, Entf, Rücktaste, Strg+A | Alles verhält sich wie in einem Browser; der Cursor steht an der richtigen Stelle. |
| Strg+C, Strg+X und Strg+V in den Feldern | Die Ereignisse laufen; die Seite meldet sie unter "Text kopieren". |

### G. Bericht

| Prüfung | Erwartetes Ergebnis |
|---------|--------------------|
| Für jede Kombination die Spalten "Ergebnis" und "Screenshot" in der Tabelle oben ausgefüllt | Jede Abweichung steht mit Punkt (A bis F), Beschreibung und Screenshot da. Daraus entstehen die Folgetickets; die Behebung ist nicht Teil dieser Prüfung. |
