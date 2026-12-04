# Installation sur Windows

Cette procédure installe GamblingTool sur un PC Windows 10 ou 11 (64 bits) :

- l'interface, `GamblingTool.App.exe` ;
- le collecteur, `GamblingTool.Collector.exe`, lancé par le Planificateur de tâches au démarrage de Windows, chaque
  matin à 08:01 et toutes les 30 minutes.

Les deux exe sont **autonomes** : ils n'ont pas besoin de .NET sur le PC. Le SDK .NET 10 ne sert qu'à les produire
(étape 2). Les commandes sont à taper dans **PowerShell** (application « Terminal » de Windows).

Il faut que **votre compte Windows soit administrateur** du PC : l'étape 5 se fait dans un terminal administrateur
et la tâche doit tourner sous votre compte, sur vos données.

## 1. Récupérer le code

Avec [Git](https://git-scm.com/download/win), dans le dossier de votre choix :

```powershell
git clone https://github.com/ValentinRiu/GamblingTool.git
```

```powershell
cd GamblingTool
```

```powershell
git checkout claude/ecstatic-darwin-u816gn
```

Si le dépôt est déjà cloné : `git pull` dans son dossier.

## 2. Publier les exe

Il faut le [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) (`dotnet --version` doit afficher 10.x).
Depuis le dossier `GamblingTool` :

```powershell
dotnet publish src/GamblingTool.Collector -p:PublishProfile=win-x64
```

```powershell
dotnet publish src/GamblingTool.App -p:PublishProfile=win-x64
```

Résultat : `publish\win-x64\GamblingTool.Collector.exe` (environ 40 Mo) et `publish\win-x64\GamblingTool.App.exe`
(environ 50 Mo).

## 3. Copier les exe à leur place

Un dossier à vous, qui ne bougera plus (la tâche planifiée pointe dessus) :

```powershell
New-Item -ItemType Directory -Force "$env:LOCALAPPDATA\Programs\GamblingTool"
```

```powershell
Copy-Item publish\win-x64\*.exe "$env:LOCALAPPDATA\Programs\GamblingTool"
```

Pour avoir l'interface dans le menu Démarrer : ouvrez ce dossier
(`explorer "$env:LOCALAPPDATA\Programs\GamblingTool"`), clic droit sur `GamblingTool.App.exe` > **Épingler à
l'écran de démarrage**.

## 4. Lancer l'interface et saisir la clé API

```powershell
& "$env:LOCALAPPDATA\Programs\GamblingTool\GamblingTool.App.exe"
```

Au premier lancement, la fenêtre **Clé The Odds API** s'ouvre : collez votre clé et cliquez sur **Enregistrer**. Elle
est vérifiée par un appel gratuit, puis enregistrée dans `%AppData%\GamblingTool\settings.json`. La base de données
(`gamblingtool.db`) et les journaux (`logs\`) sont dans le même dossier.

Windows SmartScreen peut afficher « Windows a protégé votre ordinateur » (les exe ne sont pas signés) :
**Informations complémentaires** > **Exécuter quand même**.

Facultatif : cliquez sur **Lancer une passe** (en bas de l'onglet Paris) pour une première collecte tout de suite.

## 5. Créer la tâche planifiée

Ouvrez un terminal **administrateur** : clic droit sur le bouton Démarrer > **Terminal (administrateur)**, puis
acceptez la demande d'autorisation. Dans ce terminal :

```powershell
& "$env:LOCALAPPDATA\Programs\GamblingTool\GamblingTool.Collector.exe" install
```

Il doit afficher « Tâche « GamblingTool Collecteur » installée : au démarrage de Windows (après 2 min), chaque matin à
08:01 et toutes les 30 minutes… ». Relancer `install` remplace la tâche, sans doublon (utile si vous déplacez les exe).

La tâche lance `GamblingTool.Collector.exe run --home "<vos données>"` sous votre compte, **même si vous n'avez pas
ouvert de session**, sans enregistrer votre mot de passe. Une passe ne fait que ce qui reste à faire dans le budget de
crédits du jour : la lancer toutes les 30 minutes ne coûte rien de plus.

## 6. Vérifier dans le Planificateur de tâches

Touche Windows, tapez **Planificateur de tâches**, ouvrez-le, puis cliquez sur **Bibliothèque du Planificateur de
tâches** à gauche. La tâche **GamblingTool Collecteur** est dans la liste. Double-cliquez dessus :

- **Général** : « Exécuter même si l'utilisateur n'est pas connecté » et « Ne pas stocker le mot de passe » sont
  choisis, le compte est le vôtre ;
- **Déclencheurs** : trois lignes, « Au démarrage » (retard de 2 minutes), « Tous les jours » à 08:01, « Une fois »
  à 00:15 avec « Répéter la tâche toutes les 30 minutes indéfiniment » ;
- **Actions** : « Démarrer un programme », le chemin de `GamblingTool.Collector.exe` et `run --home "…"` ;
- **Conditions** : « Sortir l'ordinateur du mode veille pour exécuter cette tâche » est coché ;
- **Paramètres** : « Exécuter la tâche dès que possible si un démarrage planifié est manqué » est coché, et « Si la
  tâche est déjà en cours d'exécution… » vaut « Ne pas démarrer une nouvelle instance ».

Puis clic droit sur la tâche > **Exécuter**. Après quelques secondes, appuyez sur F5 : la colonne **Résultat de la
dernière exécution** doit indiquer « L'opération a réussi. (0x0) » (voir les codes à la fin).

Le même contrôle en ligne de commande :

```powershell
schtasks /Query /TN "GamblingTool Collecteur" /V /FO LIST
```

## 7. Vérifier le journal

```powershell
Get-Content "$env:APPDATA\GamblingTool\logs\collector-$(Get-Date -Format yyyy-MM-dd).log" -Tail 30
```

Une passe réussie y écrit « Collecteur lancé. », « Passe N démarrée », une ligne par appel à The Odds API
(`GET sports/... : 200 OK en … ms, coût …`), puis « Passe N réussie : … ». La clé API n'y figure jamais. Les passes
lancées depuis l'interface sont dans `app-<date>.log`.

## 8. Vérifier au démarrage de Windows

Redémarrez le PC, attendez 3 minutes, puis ouvrez l'interface : en bas de l'onglet Paris, **Dernière passe** doit
indiquer l'heure du démarrage (« réussie »). Le journal du jour montre aussi cette passe.

## 9. Réveil de l'ordinateur

La tâche demande à réveiller le PC **en veille** (pas éteint ni en veille prolongée). Il faut que les minuteurs de
réveil soient autorisés : Panneau de configuration > Options d'alimentation > **Modifier les paramètres du mode** >
**Modifier les paramètres d'alimentation avancés** > Veille > **Autoriser les minuteurs de réveil** : **Activer**
(sur secteur et sur batterie). Si le PC était éteint, la capture manquée est faite au démarrage suivant et la fenêtre
est notée en retard ou manquée dans les trous de collecte.

## Mettre à jour

Reprenez les étapes 1 (`git pull`), 2 et 3. Si une passe tourne pendant la copie, l'exe est verrouillé : réessayez un
peu plus tard. Inutile de relancer `install`, sauf si vous avez changé le dossier des exe.

## Désinstaller

Dans un terminal administrateur :

```powershell
& "$env:LOCALAPPDATA\Programs\GamblingTool\GamblingTool.Collector.exe" uninstall
```

Puis supprimez le dossier `%LOCALAPPDATA%\Programs\GamblingTool`. Vos données (`%AppData%\GamblingTool` : base,
réglages, journaux) restent en place ; supprimez ce dossier aussi pour tout effacer.

## Dépannage

**Codes de sortie** du collecteur, que le Planificateur affiche dans « Résultat de la dernière exécution » (`0x2` pour
le code 2, etc.) :

| Code | Signification | Que faire |
|---|---|---|
| 0x0 | Passe réussie. | |
| 0x1 | Erreur de The Odds API (réseau, quota, clé refusée). | Voir le journal ; la passe suivante réessaie. |
| 0x2 | Aucune clé API. | Saisir la clé dans l'interface (bouton **Clé API…**). |
| 0x3 | Une passe tournait déjà (lancée depuis l'interface). | Rien : la suivante passera. |
| 0x5 | Erreur inattendue. | Le journal contient l'erreur complète. |
| 0x6 | `install` / `uninstall` sans droits administrateur. | Utiliser un terminal administrateur. |
| 0x41303 | La tâche n'a pas encore tourné. | Clic droit > Exécuter pour tester. |

**« Accès refusé » ou code 6 à l'installation** : le terminal n'est pas en administrateur (étape 5).

**La tâche ne démarre pas, message sur l'ouverture de session en tant que tâche** : certains PC n'autorisent pas les
tâches « sans session ouverte ». Dans le Planificateur, onglet **Général** de la tâche, choisissez **N'exécuter que si
l'utilisateur est connecté** : la collecte n'a alors lieu que pendant que votre session est ouverte (même
verrouillée).

**Aucune passe au démarrage** : vérifiez l'onglet **Historique** de la tâche (activez-le avec **Activer l'historique
de toutes les tâches** dans le panneau de droite) et le journal du jour.
