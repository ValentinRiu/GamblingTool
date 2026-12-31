# GamblingTool

Outil personnel de recherche sur les paris sportifs. Il collecte les cotes réelles des bookmakers français et leurs résultats
via [The Odds API](https://the-odds-api.com), puis simule des paris (manuels ou par stratégies automatiques) avec de
l'argent fictif. Spec : issue #2.

## Projets

| Projet | Rôle |
|---|---|
| `src/GamblingTool.Core` | Domaine, règles, persistance SQLite, client The Odds API. Expose l'API applicative (`GamblingToolApp`). |
| `src/GamblingTool.Collector` | Ligne de commande : exécute une passe de collecte (lancée par le Planificateur de tâches Windows). |
| `src/GamblingTool.App` | Interface Avalonia. |
| `tests/GamblingTool.Tests` | Tests de scénario xUnit, uniquement via l'API applicative (fausse horloge, réponses HTTP enregistrées, SQLite réel). |

## Prérequis

- SDK .NET 10

## Configuration

Les fichiers sont dans `%AppData%/GamblingTool/` (la variable d'environnement `GAMBLINGTOOL_HOME` permet d'en changer) :

- `settings.json` : `{ "ApiKey": "<votre clé The Odds API>", "MonthlyCreditCap": 500 }` (jamais dans le dépôt).
  Au premier lancement sans clé, l'interface la demande, la vérifie par un appel gratuit et l'enregistre ici ; le
  bouton **Clé API…** (en bas de l'onglet Paris) permet d'en changer. Sans clé, le collecteur s'arrête avec un message
  et le code de sortie 2.
  `MonthlyCreditCap` est le plafond mensuel de crédits (500 par défaut, l'offre gratuite). Le collecteur ne le dépasse
  jamais : chaque jour, il peut dépenser (plafond − crédits déjà consommés ce mois-ci avant aujourd'hui) / jours restants
  dans le mois. Le mois est compté en UTC, et un « jour » va d'une capture du matin à la suivante (8 h, heure de
  Paris) : les clôtures et les scores de la nuit ne prennent jamais les crédits de la capture du lendemain. Il dépense dans cet ordre : cotes du matin (les sports qui ont le plus
  d'événements d'abord), scores des sports avec des paris en cours, autres scores. Chaque appel est journalisé avec son
  coût dans la table `api_calls`. Les scores d'un sport attendent qu'aucun de ses matchs ne soit en cours (coup
  d'envoi il y a moins de 2 heures) : un seul appel règle toute la soirée, sans attendre plus de 12 heures.
  `MorningOddsBudgetPercent` (60 par défaut) : part du budget du jour que les cotes du matin peuvent prendre ; le reste
  est gardé pour les scores (sans eux, les paris ne sont jamais réglés) et les clôtures. 100 ne garde rien.
  `ClosingOddsEnabled` (`true` par défaut) active les captures de clôture : une passe capture les cotes des événements
  qui commencent dans les 30 minutes et n'en ont pas encore, en dernier dans le budget. Une clôture manquée est
  enregistrée comme trou de collecte. `ClosingOddsOnlyForBets` (`true` par défaut) ne capture la clôture que des
  matchs qui ont un pari, les seuls où l'écart avec la clôture est mesuré : bien moins de crédits.
  `SportExclusionThreshold` (5 par défaut, 0 pour désactiver) règle l'exclusion automatique : un sport est exclu des
  paris quand ses N derniers événements terminés n'ont tous obtenu aucun résultat (non réglables, 3 jours après le
  coup d'envoi) alors que ses scores ont été demandés à temps : un match perdu parce que le collecteur ne tournait
  pas (PC éteint) ne compte pas. Il n'est plus collecté (nouvel essai une fois par semaine), mais les scores de ses matchs déjà
  enregistrés continuent d'être demandés : dès qu'un résultat revient, il est de nouveau ouvert aux paris. La couverture d'un sport = événements réglés (résultat ou annulation) / événements terminés.
  `ManualBookmaker` (`winamax_fr` par défaut) : le bookmaker du compte Manuel ;
- `gamblingtool.db` : la base SQLite ;
- `logs/` : les journaux, un fichier par jour (heure de Paris) et par programme, `collector-2026-12-04.log` pour le
  collecteur et `app-2026-12-04.log` pour les passes lancées depuis l'interface. Chaque passe y note son début, chaque
  appel à The Odds API (chemin, statut, durée, coût, quota restant), son bilan, les trous de collecte et, en cas
  d'échec, l'erreur complète. Un fichier qui atteint 5 Mo continue dans `….1.log` ; les fichiers de plus de 30 jours
  sont supprimés. La clé API n'y apparaît jamais, même dans les adresses des appels.

Codes de sortie du collecteur : 0 succès, 1 erreur de The Odds API, 2 clé absente, 3 passe déjà en cours,
4 ligne de commande invalide, 5 erreur inattendue (détails dans le journal), 6 droits administrateur requis.

## Stratégies automatiques

Elles se définissent dans l'onglet **Stratégies** de l'application, et sont enregistrées dans la base (le collecteur
les lit à chaque passe) :

- **Définir** : un nom, un type (classe C#), ses paramètres (un champ par paramètre déclaré par la classe) et la mise
  (`Montant fixe` en euros entiers, ou `Pourcentage du solde` arrondi à l'euro inférieur, 1 € minimum).
- **Affecter** : le tableau « Bookmakers » coche, pour chaque stratégie, les bookmakers où elle parie. Chaque case
  cochée a son propre compte (100 € par cycle), nommé « Stratégie · bookmaker ». Décocher arrête les paris sans perdre
  le compte ; recocher le reprend. Le changement vaut à partir de la prochaine capture du matin.
- **Modifier** une stratégie la garde telle quelle, avec ses comptes, ses paris et son historique : les nouveaux
  réglages comptent dès sa prochaine décision, les paris déjà placés gardent les leurs. Le résultat global mélange
  donc les réglages successifs ; pour comparer deux réglages, mieux vaut « Dupliquer ». **Archiver** arrête une
  stratégie en gardant son historique.

Juste après la capture du matin, chaque compte actif décide une fois pour la journée : ses propositions passent par
les mêmes règles que les paris manuels (refusées si invalides, avec la raison dans le journal `strategy_log`). Un
compte de stratégie à sec se recharge seul.

- **Filtres communs**, tous facultatifs et sans coût en crédits (calculés sur les cotes de la capture du matin) :
  marge max du bookmaker sur le match, écart min de la cote avec la moyenne des autres bookmakers, meilleure cote du
  marché seulement, issues retenues (1, N, 2), délai min et max avant le coup d'envoi, nombre min de bookmakers sur le
  match, jours du match, matchs sans nul uniquement ou avec nul uniquement. La stratégie ne voit que les matchs qui passent les filtres de match ; une proposition qui ne
  passe pas un filtre est écartée et notée dans le journal avec la raison.
- `OddsGap` (exemple fourni) : sur chaque match coté par le bookmaker, prend l'issue à la plus forte cote et la joue si
  cette cote dépasse `MinOdds` et dépasse d'au moins `MinGap` la deuxième plus forte. Options : `MaxOdds`,
  `Sport` (préfixe de clé, ex. `soccer`).
- `OddsRange` (configurable) : sur chaque match coté par le bookmaker, joue la plus faible cote (`Target` = `Lowest`,
  le favori) ou la plus forte (`Highest`, l'outsider), si cette cote est entre `MinOdds` et `MaxOdds` et si l'écart
  choisi par `GapBetween` (`Lowest` : 2e plus faible − plus faible ; `Highest` : plus forte − 2e plus forte) est
  entre `MinGap` et `MaxGap`. Bornes comprises, toutes facultatives ; `Sport` en option. Un match où la cote jouée est
  partagée par deux issues est ignoré. Exemple : A 1,20 / B 2 / C 5, cote jouée la plus faible, cote min 1,20, écart
  entre les deux plus faibles au plus 1 (ici 0,80) : pari sur A.
- **Archivées** : la case « Afficher les stratégies archivées » les montre dans la liste. « Réactiver » remet une
  stratégie archivée en jeu avec ses règles, ses comptes et son historique, sur les bookmakers où elle a un compte
  (refusé tant qu'une stratégie en cours porte le même nom). « Dupliquer » ouvre une
  nouvelle stratégie avec les mêmes réglages, à modifier avant de l'enregistrer.
- **Comparer matchs à 2 et 3 issues** : la collecte est commune à toutes les stratégies. Collecter les deux types
  (onglet Collecte, « Tous » ou une sélection), puis dupliquer la stratégie : une copie avec « Matchs sans nul
  uniquement », une avec « Matchs avec nul uniquement ». Elles jouent sur les mêmes captures, en même temps.
- **Repartir de zéro** (bouton sous la liste des stratégies, avec confirmation) : efface toutes les stratégies, tous
  les comptes et tous les paris, compte Manuel compris, puis installe 9 stratégies de départ (`OddsRange` et `Combo`), à 5 € fixes
  par pari, sur `winamax_fr` et `unibet_fr` (un compte par stratégie et bookmaker). Elles viennent du bilan de la
  première session de test (16–26 décembre 2026) :
  - Favoris moyens (tous matchs) : la plus faible cote, 1,46–2,00 ;
  - Outsiders légers (2 issues) : la plus forte cote, 2,01–3,00, matchs sans nul ;
  - Outsiders légers (tous matchs) : la plus forte cote, 2,01–3,00 ;
  - Gros outsiders : la plus forte cote, 3,01 et plus ;
  - Favori extérieur : la plus faible cote, 1,50–2,00, seulement si c'est l'équipe à l'extérieur (filtre Issues = 2) ;
  - Outsider extérieur : la plus forte cote, 2,01–3,00, seulement si c'est l'équipe à l'extérieur ;
  - Favori serré : la plus faible cote, 1,75–2,00 (matchs équilibrés) ;
  - Combiné 2 favoris : combinés de 2 favoris cotés 1,30–1,60, jusqu'à 3 par jour (`Combo`) ;
  - Combiné 2 favoris extérieurs : combinés de 2 favoris à l'extérieur cotés 1,50–2,00, jusqu'à 3 par jour.

  Les cotes, scores et réglages collectés sont conservés, et les nouvelles stratégies décident dès la passe suivante,
  sur la capture du matin déjà faite. Refusé pendant une passe du collecteur.
- `Combo` : des combinés faits avec les issues que retiendrait `OddsRange` (mêmes réglages). Les sélections qui passent
  les filtres sont classées, les plus sûres d'abord (`Order` = `Safest`) ou les matchs les plus proches (`Soonest`),
  puis regroupées par `Legs` (2 à 10) sur des matchs différents : au plus `Combos` combinés par jour (1 par défaut).
  Un groupe incomplet est abandonné, et un filtre écarte une sélection sans faire tomber tout le combiné.
- Un paramètre peut être un choix (`StrategyParameterKind.Choice`, liste déroulante dans l'éditeur), et une stratégie
  peut vérifier ses paramètres ensemble (`IDescribedStrategy.Validate`, ex. min ≤ max) à l'enregistrement.
- Nouvelle stratégie : une classe publique de `GamblingTool.Core` qui implémente `IStrategy` (constructeur sans
  paramètre, sans état). Elle reçoit les matchs à venir avec les cotes de tous les bookmakers, ses paramètres et l'état
  de son compte, et renvoie des simples ou des combinés. En implémentant `IDescribedStrategy`, elle décrit ses
  paramètres et l'éditeur affiche leurs champs. Son nom de type est celui de la classe sans le suffixe `Strategy`.

Dans l'onglet Paris, le sélecteur de compte affiche n'importe quel compte (« inactif » pour une stratégie archivée ou
décochée) ; seul le compte Manuel accepte des paris à la main. La courbe montre les gains et pertes du cycle en cours : elle part de 0 €, bouge à chaque pari réglé (gain moins
mise) et passe en rouge sous 0, en vert au-dessus.

## Sports collectés

L'onglet **Collecte** choisit les sports sur lesquels le collecteur dépense des crédits (cotes du matin et clôtures) :
**tous les sports**, **seulement les sports sans nul** (2 issues : victoire ou défaite) ou **ma sélection** (cases à
cocher, avec un bouton qui coche les sports sans nul). Un sport est « sans nul » quand ses cotes capturées n'ont
jamais de nul ; tant qu'il n'a jamais été capturé, c'est supposé d'après son type (basket, tennis, football américain,
baseball, MMA et NHL sans nul ; football, rugby, handball, hockey européen avec nul). Dans le mode « sans nul », de
nouveaux tournois de tennis, par exemple, sont pris automatiquement. Les matchs déjà enregistrés d'un sport ignoré
gardent leurs scores, pour que leurs paris soient réglés. L'onglet rappelle aussi le budget du jour et la part réservée
aux cotes du matin.

**Sports sans résultats** : quand les derniers matchs terminés d'un sport sont tous restés sans score (5 par défaut,
`SportExclusionThreshold`), l'API ne donne pas ses résultats (MMA, hockey finlandais, NBL… selon les périodes). Ses
paris ne pourraient jamais être réglés : il est exclu des paris et n'est plus collecté, quel que soit le mode, et
l'onglet l'affiche « exclu : pas de résultats ». Il est retenté une fois par semaine, au cas où les résultats
reviendraient ; un résultat obtenu le remet en jeu.

Le filtre de stratégie **Matchs sans nul uniquement** écarte, lui, les matchs qu'un bookmaker au moins cote avec un nul.

## Comparatif des comptes

L'onglet **Comparatif** met tous les comptes côte à côte, sur tous leurs cycles, triables par colonne : paris (en
cours, gagnés / perdus / remboursés), taux de réussite = gagnés / (gagnés + perdus), mises, ROI = (gains − mises) /
mises des paris réglés, résultat net = solde + mises en cours − total rechargé, cycles de 100 € consommés (cycle en
cours compris), et écart avec la clôture = moyenne de (cote obtenue / cote de clôture − 1) sur les paris qui ont une
cote de clôture (pour un combiné : produit des cotes obtenues / produit des cotes de clôture, toutes ses sélections
devant en avoir une). Un écart positif signifie que le compte prend de meilleures cotes que le marché juste avant le
match.

## Exports et analyse

En bas de l'onglet **Comparatif**, **Exports CSV** enregistre les paris (une ligne par sélection, avec le match, la
cote, la cote de clôture et le résultat) ou toutes les cotes collectées (une ligne par capture, bookmaker et issue,
avec le résultat de l'issue), sur une période en jours de Paris. Le format **Excel** (point-virgule, virgule décimale,
heures de Paris) s'ouvre directement dans Excel en français ; le format **Standard** (virgule, point décimal, heures
UTC) convient à Python, R ou un tableur en anglais.

Le collecteur sait aussi exporter, pour automatiser :

```bash
dotnet run --project src/GamblingTool.Collector -- export bets paris.csv --from 2026-12-01 --to 2026-12-31 --format excel
```

```bash
dotnet run --project src/GamblingTool.Collector -- export odds cotes.csv --from 2026-12-01
```

Le schéma de la base SQLite, les colonnes des exports et des exemples de requêtes d'analyse (SQL, Python) sont
décrits dans [docs/schema.md](docs/schema.md).

## Installation sur Windows

La procédure pas à pas est dans [docs/installation-windows.md](docs/installation-windows.md) : publier les exe
autonomes, les copier, saisir la clé API, puis créer la tâche planifiée du collecteur.

```bash
dotnet publish src/GamblingTool.Collector -p:PublishProfile=win-x64
```

```bash
dotnet publish src/GamblingTool.App -p:PublishProfile=win-x64
```

Les exe autonomes (win-x64, sans .NET à installer) arrivent dans `publish/win-x64/`.

Commandes du collecteur :

- `GamblingTool.Collector` ou `GamblingTool.Collector run` : une passe ;
- `GamblingTool.Collector install` (terminal administrateur) : crée ou remplace la tâche « GamblingTool Collecteur » du
  Planificateur de tâches, qui lance une passe au démarrage de Windows, chaque matin à 08:01 et toutes les 30 minutes,
  même sans session ouverte, rattrape les démarrages manqués et réveille l'ordinateur ;
- `GamblingTool.Collector uninstall` (terminal administrateur) : retire cette tâche ;
- `GamblingTool.Collector export …` : exports CSV (voir plus haut) ;
- `--home <dossier>`, avec toute commande : dossier des données (par défaut `%AppData%/GamblingTool`).

## Commandes de développement

```bash
dotnet build
```

```bash
dotnet test
```

```bash
dotnet run --project src/GamblingTool.Collector
```

```bash
dotnet run --project src/GamblingTool.App
```
