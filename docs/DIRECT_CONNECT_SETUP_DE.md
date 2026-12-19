# StolenPlayer v0.1.0-alpha.1 · Direktverbindung

Beide Spieler brauchen dieselbe Spiel- und Mod-Version. Der Host lädt die Kampagne. Spieler 2 bleibt bis zum Beitritt im Hauptmenü. Die Einladung enthält Adresse, Port und Beitrittscode. Teilt sie nur privat. Der Spielverkehr ist **nicht verschlüsselt**.

## Im selben Heimnetz

Der Host wählt unter **ADDRESS FOR PLAYER 2** die Option **Local Network**. Eine Portweiterleitung ist dafür nicht nötig. Die Adresse `127.0.0.1` verweist immer auf den eigenen PC.

## Über das Internet

Nur der Host benötigt eine von außen erreichbare IPv4-Adresse. Prüft zuerst die Internetübersicht des Routers. Bei **CGNAT** oder **DS-Lite** reicht eine lokale Portfreigabe in der Regel nicht aus. Dann kann der andere Spieler mit öffentlicher IPv4 hosten.

1. Ermittelt mit `ipconfig` die lokale IPv4-Adresse des Host-PCs. Eine **DHCP-Reservierung** im Router sorgt dafür, dass der PC diese Adresse behält.
2. Leitet im Router **UDP 27960** an dieselbe Portnummer auf dem Host-PC weiter. Falls ihr in F8 einen anderen Port wählt, verwendet ihn auch im Router. Vermeidet Portbereiche und eine vollständige Freigabe des PCs.
3. Prüft, ob die Windows-Firewall das Spiel im verwendeten privaten Netzwerk zulässt. Entfernt die Portweiterleitung, wenn ihr sie nicht mehr braucht.
4. Tragt im F8-Menü die öffentliche IPv4-Adresse des Routers oder einen darauf verweisenden DNS-Namen ein. Bei aktivem VPN kann eine IP-Abfrageseite die Adresse des VPN-Anbieters anzeigen.

## Verbinden

1. Der Host wählt vor dem Laden im Hauptmenü **F8 → Host Game → Prepare Session**.
2. Unter **ADDRESS FOR PLAYER 2** die passende Adresse wählen, **Copy Invitation** anklicken und die Einladung privat senden.
3. Mit **Close** das Menü schließen und die Kampagne starten oder laden. **Stop Hosting** bricht die Sitzung ab. Die Sitzung kann schon vor dem Prolog vorbereitet werden. Bei **Multiplayer temporarily locked** spielt der Host den Prolog allein zu Ende. Sobald die Welt bereit ist, erscheint **Multiplayer unlocked**. Die Einladung bleibt gültig.
4. Spieler 2 kopiert die Einladung und wählt im Hauptmenü **F8 → Join Game → Paste → Connect**.

Die Rückkehr ins Hauptmenü beendet die Sitzung. Nach einer Sitzung als Spieler 2 vor dem Hosten oder Einzelspielen das Spiel neu starten.

## Fehlerbehebung

| Problem | Was ihr prüfen könnt |
| --- | --- |
| F8 reagiert nicht | Im Hauptmenü oben rechts die konfigurierte Taste prüfen (`Network.MenuKey`, standardmäßig F8). Im Spielordner nach `BepInEx\plugins\TS2MP\TS2MP.Plugin.dll` sehen. |
| **Waiting for the host** | Nach der Freigabe durch den Host mit **Try again** dieselbe Einladung erneut verwenden. **Cancel** führt zurück ins Hauptmenü. |
| **Host not ready yet** | Warten, bis der Host die Welt geladen und den Prolog abgeschlossen hat. |
| **No response from the host** | Adresse und UDP-Port vergleichen. Bei Internetverbindungen Portweiterleitung, Firewall und öffentliche IPv4 prüfen. |
| **Incorrect or expired join code** | Nach jedem Start mit **Copy Invitation** eine neue Einladung erstellen. |
| Versionskonflikt | Dieselbe Spielversion und dasselbe Mod-ZIP auf beiden PCs verwenden. |

Die Sitzungsprotokolle liegen unter `%LOCALAPPDATA%\TS2MP\logs`. Für eine [Fehlermeldung](https://github.com/wake2201/stolenplayer/issues/new/choose) helfen passende Auszüge aus beiden `plugin.log`-Dateien. Entfernt vorher Adressen, Einladungen, Benutzernamen und persönliche Pfade.
