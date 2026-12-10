# Moniteur PC

Widget de bureau pour Windows qui affiche en direct l'état du PC : températures, puissance, utilisation et fréquences du processeur et de la carte graphique, mémoire vive et ventilateurs. Il propose aussi quelques outils pratiques pour le jeu.

![Moniteur PC](docs/screenshots/moniteurpc.png)

## Fonctions

- **Processeur** : température, puissance (W), utilisation, fréquence maximale.
- **Carte graphique** : température et point chaud, puissance, utilisation, fréquence, mémoire vidéo, ventilateur.
- **Réglage du ventilateur de la carte graphique** : mode automatique (courbe du pilote) ou manuel de 30 à 100 %. Le ventilateur est toujours rendu au pilote quand on quitte l'application.
- **Mémoire vive** : utilisation, fréquence réelle comparée au profil XMP (avec une alerte si le XMP n'est pas activé), barrettes, latence.
- **Libérer la mémoire** : vide la mémoire inactive des programmes et le cache de réserve, sans fermer aucun programme.
- **Boost jeu** : donne la priorité au jeu en cours et met en retrait les programmes d'arrière-plan courants. Tout est rétabli à l'arrêt du Boost.
- **Petit widget en jeu** : images par seconde (FPS) et consommation du PC. Les FPS sont lus à partir des événements de Windows (ETW), comme le fait PresentMon : rien n'est injecté dans le jeu, donc pas de risque avec les anti-triche.
- **Consommation totale** du processeur et de la carte graphique.
- Couleurs selon la température : rouge = normal, ambre = chaud, blanc = trop chaud.

## Prérequis

- Windows 10 ou 11, 64 bits.
- Droits administrateur : ils sont nécessaires pour lire les capteurs, compter les FPS et libérer la mémoire.
- Le pilote **PawnIO** pour la température et la puissance du processeur. L'installateur propose de l'installer. PawnIO est un programme séparé, sous licence GPL : voir [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Puissance des cartes NVIDIA : elle est lue directement dans le pilote (`nvml.dll`) quand les capteurs ne la donnent pas.

## Installation

1. Téléchargez `MoniteurPC-Setup-x.y.z.exe` dans la page **Releases** du dépôt.
2. Vérifiez si vous le souhaitez son empreinte SHA-256, indiquée dans la release :
   ```powershell
   Get-FileHash .\MoniteurPC-Setup-1.0.1.exe -Algorithm SHA256
   ```
3. Lancez l'installateur. Options proposées :
   - raccourci sur le Bureau ;
   - démarrage automatique avec Windows (une tâche planifiée qui lance le widget avec les droits administrateur, sans demande d'autorisation à chaque fois) ;
   - installation du pilote PawnIO.

L'installateur contient sa propre version de .NET : il n'y a rien d'autre à installer. Il n'est pas signé numériquement, donc Windows SmartScreen peut afficher un avertissement au premier lancement.

![Options de l'installateur](docs/screenshots/installation/options.png)

## Utilisation

- Le widget reste sur le Bureau. L'épingle le garde au premier plan, le tiret le réduit et la croix le ferme.
- **Boost jeu** : à activer pendant une partie, puis à désactiver pour tout remettre comme avant.
- **Libérer la mémoire** : à utiliser quand la mémoire vive est presque pleine.
- **Vitesse ventilateur** : cliquez sur « Auto » pour passer en manuel, réglez le curseur, puis recliquez pour rendre la main au pilote.

Options en ligne de commande, pour le diagnostic :

| Commande | Effet |
|---|---|
| `MoniteurPC.exe --dump <fichier>` | Liste tous les capteurs détectés dans le fichier, puis quitte. |
| `MoniteurPC.exe --clean <fichier>` | Libère la mémoire, écrit le résultat, puis quitte. |
| `MoniteurPC.exe --fpstest <fichier>` | Mesure les FPS pendant 8 s, puis quitte. |
| `MoniteurPC.exe --fantest <fichier>` | Force le ventilateur de la carte graphique à 70 % pendant 8 s, mesure, puis rend la main au pilote. |

## Compiler depuis les sources

Prérequis : le [SDK .NET 10](https://dotnet.microsoft.com/download).

```powershell
dotnet publish -c Release -r win-x64 --self-contained -o installer/app -p:DebugType=none -p:DebugSymbols=false
```

L'installateur se construit avec [Inno Setup](https://jrsoftware.org/isinfo.php) à partir de `installer/MoniteurPC.iss`. Le script attend :
- l'application publiée dans `installer/app/` ;
- `PawnIO_setup.exe` dans `installer/redist/`.

## Technologies

- C# / WPF, .NET 10
- [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) pour les capteurs
- [Microsoft.Diagnostics.Tracing.TraceEvent](https://www.nuget.org/packages/Microsoft.Diagnostics.Tracing.TraceEvent) pour les FPS (ETW)
- Inno Setup pour l'installateur

## Licence

Distribué sous licence [MIT](LICENSE) : vous pouvez utiliser, copier, modifier et redistribuer ce code librement, à condition de conserver la mention de copyright et le texte de la licence. Le logiciel est fourni « tel quel », sans garantie.
