# Vigie

Gestionnaire des tâches pour Windows 10 et 11, pensé pour les PC de jeu : processus, performances, capteurs, disques, ventilateurs et overclocking de la carte graphique, dans une seule fenêtre.

## Fonctions

- **Processus** : regroupés par application avec leur icône, totaux et colonnes colorées selon l'utilisation, propriétés et emplacement du fichier au clic droit.
- **Performance** : processeur, mémoire, chaque disque, réseau et carte graphique en courbes.
- **Capteurs** : températures, fréquences, puissances, charges et tensions de tous les composants.
- **Disques** : santé et attributs SMART façon CrystalDiskInfo, répartition de l'espace par catégorie.
- **Ventilateurs** : courbes personnalisées (graphique, mix, hystérésis), noms et rôles, bouton d'identification.
- **Overclocking GPU** : NVIDIA et AMD Radeon RX 5000 ou plus récentes (fréquences, mémoire, limite de puissance, ventilateurs), jusqu'aux bornes du pilote, avec un repère recommandé sur chaque réglage. La partie AMD n'a pas encore été testée sur une vraie carte.
- **Démarrage** : activer, désactiver ou retirer les applications lancées au démarrage.
- **Réglages** (bouton en bas à gauche) : toujours ouvrir Vigie en administrateur sans la demande de Windows, et remplacer le Gestionnaire des tâches (clic droit sur la barre des tâches et Ctrl+Maj+Échap ouvrent Vigie, le Gestionnaire Windows reste accessible).

## Installation

1. Télécharger `Vigie.exe` dans la dernière version de la page [Releases](../../releases).
2. Le lancer. Aucune installation n'est nécessaire.

Windows SmartScreen affiche « Windows a protégé votre ordinateur » car l'exe n'est pas signé : cliquer sur « Informations complémentaires » puis « Exécuter quand même ».

Les températures du processeur, le réseau par processus, le contrôle des ventilateurs et l'overclocking demandent les droits administrateur : bouton « Relancer en admin » dans Vigie.

Certains antivirus signalent le pilote de lecture des capteurs utilisé par LibreHardwareMonitor. Le code source est ici pour vérifier.

## Compiler

Prérequis : SDK .NET 8.

```powershell
dotnet publish . -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

Tests intégrés : `Vigie.exe --selftest` (code de sortie 0 si tout passe).

## Bibliothèques

[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0), [NvAPIWrapper](https://github.com/falahati/NvAPIWrapper) (LGPL-3.0), [WPF-UI](https://github.com/lepoco/wpfui) (MIT), [TraceEvent](https://github.com/microsoft/perfview) (MIT). L'overclocking AMD passe par la bibliothèque ADL livrée avec le pilote AMD.

## Licence

MIT, voir [LICENSE](LICENSE).
