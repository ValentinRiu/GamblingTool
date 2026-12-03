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
  `MonthlyCreditCap` est le plafond mensuel de crédits (500 par défaut, l'offre gratuite). Le collecteur ne le dépasse
  jamais : chaque jour, il peut dépenser (plafond − crédits déjà consommés ce mois-ci avant aujourd'hui) / jours restants
  dans le mois, mois et jours comptés en UTC. Il dépense dans cet ordre : cotes du matin (les sports qui ont le plus
  d'événements d'abord), scores des sports avec des paris en cours, autres scores. Chaque appel est journalisé avec son
  coût dans la table `api_calls`.
  `ClosingOddsEnabled` (`true` par défaut) active les captures de clôture : une passe capture les cotes des événements
  qui commencent dans les 30 minutes et n'en ont pas encore, en dernier dans le budget. Une clôture manquée est
  enregistrée comme trou de collecte.
  `SportExclusionThreshold` (5 par défaut, 0 pour désactiver) règle l'exclusion automatique : un sport est exclu des
  paris quand ses N derniers événements terminés n'ont tous obtenu aucun résultat (non réglables, 3 jours après le
  coup d'envoi). Ses cotes et ses scores continuent d'être demandés : dès qu'un résultat revient, il est de nouveau
  ouvert aux paris. La couverture d'un sport = événements réglés (résultat ou annulation) / événements terminés ;
- `gamblingtool.db` : la base SQLite.

## Commandes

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
