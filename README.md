# RazerBatteryTray

Affiche le niveau de batterie de vos périphériques Razer dans la zone de notification de Windows 11 — ultra-léger : **0,2 Mo de RAM, ~0 % de CPU, exe autonome de 1,8 Mo** sans dépendance (.NET non requis).

## Fonctionnalités

- **Icône dynamique** : badge coloré (dégradé continu vert → rouge selon le niveau) avec le pourcentage en gros chiffres blancs, lisible d'un coup d'œil
- **Liseré doré** sous le chiffre pendant la charge, « ? » gris si aucun périphérique ne répond
- **Compatible avec l'ensemble du catalogue Razer** : souris, claviers et casques sans fil, en filaire, dongle (HyperSpeed/HyperPolling) ou Bluetooth — protocole vérifié contre le code source du projet [OpenRazer](https://github.com/openrazer/openrazer)
- **Multi-périphériques** : l'icône affiche la batterie la plus faible, le tooltip et le menu listent chaque appareil
- **Sans Razer Synapse** : dialogue USB direct avec le matériel, fonctionne avec ou sans Synapse installé
- **Démarrage automatique** avec Windows (activable/désactivable depuis le menu clic droit)
- Rafraîchissement toutes les 60 s, ou immédiat par double-clic

## Installation

1. Télécharger `RazerBatteryTray.exe` depuis les [Releases](../../releases)
2. Le lancer — l'icône apparaît dans la zone de notification et le démarrage automatique s'active
3. Pour la voir en permanence : *Paramètres > Personnalisation > Barre des tâches > Autres icônes de la barre des tâches* → activer RazerBatteryTray

## Fonctionnement technique

L'application parle directement aux périphériques Razer via leur protocole HID propriétaire (reverse-engineered par la communauté OpenRazer) :

- Trame de commande de 90 octets envoyée en feature report (classe `0x07`, commandes `0x80` niveau / `0x84` charge)
- Le driver Razer refusant l'ouverture classique du périphérique, le handle est ouvert avec un **accès 0** — les feature reports passent quand même
- Transaction id découvert automatiquement parmi `0x3F, 0x1F, 0x9F, 0x08, 0xFF, 0x80` puis mis en cache
- Délais de relecture adaptatifs (60 → 500 ms) pour couvrir les récepteurs lents (Atheris : 400 ms)
- Repli Bluetooth : lecture de la propriété batterie maintenue par Windows pour les périphériques BLE

L'empreinte minimale vient de la compilation **NativeAOT** (pas de runtime .NET, pas de JIT) et d'une interface **Win32 pure** (pas de WinForms/WPF).

## Compilation

Prérequis : .NET 9 SDK + Visual Studio avec la charge de travail « Développement Desktop C++ » (linker requis par NativeAOT).

```powershell
dotnet publish -c Release -r win-x64
```

> Si la détection automatique du linker échoue, lancer depuis une invite développeur VS :
> `dotnet publish -c Release -r win-x64 -p:IlcUseEnvironmentalTools=true`

### Modes de diagnostic

```powershell
RazerBatteryTray.exe --probe          # écrit l'état des périphériques détectés dans probe.txt
RazerBatteryTray.exe --render out.png # génère une planche d'aperçus de l'icône à taille réelle
```

## Licence

MIT — voir [LICENSE](LICENSE).

Protocole basé sur le travail du projet [OpenRazer](https://github.com/openrazer/openrazer) (GPL-2.0) — aucune ligne de leur code n'est reprise, seule la spécification du protocole a servi de référence.
