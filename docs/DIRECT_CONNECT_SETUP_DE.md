# StolenPlayer v0.1.0-alpha.1 · Direktverbindung

Beide Spieler brauchen dieselbe Spiel- und Mod-Version. Der Host lädt die Kampagne. Spieler 2 bleibt bis zum Beitritt im Hauptmenü. Die Einladung enthält Adresse, Port und Beitrittscode. Teilt sie nur privat. Der Spielverkehr ist **nicht verschlüsselt**.

## Im selben Heimnetz

Wählt im F8-Menü die LAN-Adresse des Hosts. Eine Portweiterleitung ist dafür nicht nötig. Die Adresse `127.0.0.1` verweist immer auf den eigenen PC.

## Über das Internet

Nur der Host benötigt eine von außen erreichbare IPv4-Adresse. Prüft zuerst die Internetübersicht des Routers. Bei **CGNAT** oder **DS-Lite** reicht eine lokale Portfreigabe in der Regel nicht aus. Dann kann der andere Spieler mit öffentlicher IPv4 hosten.

1. Ermittelt mit `ipconfig` die lokale IPv4-Adresse des Host-PCs. Eine **DHCP-Reservierung** im Router sorgt dafür, dass der PC diese Adresse behält.
2. Leitet im Router **UDP 27960** an dieselbe Portnummer auf dem Host-PC weiter. Falls ihr in F8 einen anderen Port wählt, verwendet ihn auch im Router. Vermeidet Portbereiche und eine vollständige Freigabe des PCs.
3. Prüft, ob die Windows-Firewall das Spiel im verwendeten privaten Netzwerk zulässt. Entfernt die Portweiterleitung, wenn ihr sie nicht mehr braucht.
4. Tragt im F8-Menü die öffentliche IPv4-Adresse des Routers oder einen darauf verweisenden DNS-Namen ein. Bei aktivem VPN kann eine IP-Abfrageseite die Adresse des VPN-Anbieters anzeigen.

## Verbinden

1. Der Host wählt vor dem Laden im Hauptmenü **F8 → Spiel hosten → Sitzung vorbereiten**.
2. Unter **Adresse für Spieler 2** die passende Adresse wählen, **Einladung kopieren** anklicken und die Einladung privat senden.
3. F8 schließen und den Spielstand laden. Der Prolog ist nur für den Host. Ab der ersten Aufgabe nach dem Intro kann Spieler 2 beitreten.
4. Spieler 2 kopiert die Einladung und wählt im Hauptmenü **F8 → Spiel beitreten → Einfügen → Verbinden**.

Die Rückkehr ins Hauptmenü beendet die Sitzung. Nach einer Sitzung als Spieler 2 vor dem Hosten oder Einzelspielen das Spiel neu starten.

## Fehlerbehebung

| Problem | Was ihr prüfen könnt |
| --- | --- |
| F8 reagiert nicht | Ins Hauptmenü wechseln. Im Spielordner nach `BepInEx\plugins\TS2MP\TS2MP.Plugin.dll` sehen. |
| Host noch nicht bereit | Warten, bis der Host die Welt geladen und den Prolog abgeschlossen hat. |
| Host antwortet nicht | Adresse und UDP-Port vergleichen. Bei Internetverbindungen Portweiterleitung, Firewall und öffentliche IPv4 prüfen. |
| Falscher Code | Nach jedem Host-Start eine neue Einladung kopieren. |
| Versionskonflikt | Dieselbe Spielversion und dasselbe Mod-ZIP auf beiden PCs verwenden. |

Die Sitzungsprotokolle liegen unter `%LOCALAPPDATA%\TS2MP\logs`. Für eine [Fehlermeldung](https://github.com/wake2201/stolenplayer/issues/new/choose) helfen passende Auszüge aus beiden `plugin.log`-Dateien. Entfernt vorher Adressen, Einladungen, Benutzernamen und persönliche Pfade.
