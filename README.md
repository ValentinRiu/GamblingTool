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
  ouvert aux paris. La couverture d'un sport = événements réglés (résultat ou annulation) / événements terminés.
  `ManualBookmaker` (`winamax_fr` par défaut) : le bookmaker du compte Manuel. `Strategies` : les stratégies
  automatiques (voir ci-dessous) ;
- `gamblingtool.db` : la base SQLite.

## Stratégies automatiques

Chaque instance de `Strategies` a son propre compte fictif (100 € par cycle), créé à la première passe. Juste après la
capture du matin, chaque instance décide une fois pour la journée : ses propositions passent par les mêmes règles que
les paris manuels (refusées si invalides, avec la raison dans le journal `strategy_log`). Un compte de stratégie à sec
se recharge seul. Une instance mal configurée est signalée au démarrage et ignorée.

```json
{
  "Strategies": [
    {
      "Name": "Outsider 3+ écart 1",
      "Strategy": "OddsGap",
      "Bookmaker": "winamax_fr",
      "Staking": { "Mode": "Fixed", "Value": 2 },
      "Parameters": { "MinOdds": 3.0, "MinGap": 1.0 }
    }
  ]
}
```

- `Staking` : `Fixed` (montant en euros entiers) ou `PercentOfBalance` (pourcentage du solde, arrondi à l'euro
  inférieur, 1 € minimum).
- `OddsGap` (exemple fourni) : sur chaque match coté par le bookmaker, prend l'issue à la plus forte cote et la joue si
  cette cote dépasse `MinOdds` et dépasse d'au moins `MinGap` la deuxième plus forte. Options : `MaxOdds`, `Sport`
  (préfixe de clé, ex. `soccer`).
- Nouvelle stratégie : une classe publique de `GamblingTool.Core` qui implémente `IStrategy` (constructeur sans
  paramètre, sans état). Elle reçoit les matchs à venir avec les cotes de tous les bookmakers, ses paramètres et l'état
  de son compte, et renvoie des simples ou des combinés. Son nom dans `Strategy` est celui de la classe, avec ou sans le
  suffixe `Strategy`.

Dans l'interface, le sélecteur de compte affiche n'importe quel compte ; seul le compte Manuel accepte des paris à la
main. La courbe montre les gains et pertes du cycle en cours : elle part de 0 €, bouge à chaque pari réglé (gain moins
mise) et passe en rouge sous 0, en vert au-dessus.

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
