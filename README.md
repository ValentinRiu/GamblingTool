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

- `settings.json` : `{ "ApiKey": "<votre clé The Odds API>" }` (jamais dans le dépôt) ;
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
