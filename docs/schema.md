# Schéma de la base et exports CSV

La base est un fichier SQLite : `%AppData%/GamblingTool/gamblingtool.db` (ou le dossier de `GAMBLINGTOOL_HOME`).
On peut l'ouvrir avec [DB Browser for SQLite](https://sqlitebrowser.org), Python (`sqlite3`, `pandas`) ou tout outil
SQLite. **Ouvrez-la en lecture seule**, ou travaillez sur une copie, pour ne pas gêner le collecteur.

Le schéma est créé et mis à jour par l'application (migrations numérotées, version dans `PRAGMA user_version`).

## Conventions

- **Heures** : texte ISO 8601 en UTC, `2026-12-02T07:00:00.000Z`. Elles se trient et se comparent comme du texte.
  La France est en UTC+1 l'hiver et UTC+2 l'été. Dans SQLite, `datetime(x, 'localtime')` dépend de la machine :
  préférez convertir en Python (`pd.to_datetime(...).dt.tz_convert('Europe/Paris')`).
- **Argent** : entiers en centimes, colonnes `*_cents`. Divisez par 100 pour avoir des euros.
- **Cotes** : décimales (`price`, REAL), par ex. 2.10. Probabilité implicite = 1 / cote.
- **Énumérations** : stockées en texte, avec les valeurs listées ci-dessous.
- Rien n'est jamais écrasé : chaque capture de cotes est une nouvelle ligne.

## Vue d'ensemble

```mermaid
erDiagram
    sports ||--o{ events : "sport_key"
    events ||--o{ odds_snapshots : "event_id"
    odds_snapshots ||--o{ odds_prices : "snapshot_id"
    events ||--o| closing_captures : "event_id"
    accounts ||--o{ cycles : "account_id"
    accounts ||--o{ bets : "account_id"
    cycles ||--o{ bets : "cycle_id"
    bets ||--o{ selections : "bet_id"
    events ||--o{ selections : "event_id"
    odds_snapshots ||--o{ selections : "snapshot_id"
    cycles ||--o{ balance_movements : "cycle_id"
    bets ||--o{ balance_movements : "bet_id"
    strategies ||--o{ strategy_assignments : "strategy_id"
    accounts ||--o| strategy_assignments : "account_id"
    accounts ||--o{ strategy_decisions : "account_id"
    accounts ||--o{ strategy_log : "account_id"
```

## Tables

### Données collectées

**`sports`** : les sports listés par The Odds API.

| Colonne | Type | Description |
|---|---|---|
| `key` | TEXT, clé | Clé du sport, par ex. `soccer_france_ligue_one`. |
| `sport_group` | TEXT | Groupe, par ex. `Soccer`. |
| `title` | TEXT | Nom affiché, par ex. `Ligue 1 - France`. |
| `active` | INTEGER 0/1 | Saison en cours. |
| `has_outrights` | INTEGER 0/1 | Paris à long terme (non collectés). |
| `has_draw` | INTEGER 0/1 | 1 dès qu'une cote capturée (h2h) est un nul, 0 si des cotes ont été capturées sans nul, vide si jamais capturé. |
| `selected` | INTEGER 0/1 | Coché dans l'onglet Collecte (mode « Ma sélection »). |

**`events`** : les matchs, avec leur résultat.

| Colonne | Type | Description |
|---|---|---|
| `id` | TEXT, clé | Identifiant The Odds API. |
| `sport_key` | TEXT → `sports.key` | |
| `home_team`, `away_team` | TEXT | Équipes à domicile et à l'extérieur. |
| `commence_time` | TEXT | Coup d'envoi (mis à jour si le match est reporté). |
| `original_commence_time` | TEXT | Coup d'envoi de référence, pour détecter un report. |
| `status` | TEXT | `Upcoming` (pas encore de résultat), `Completed` (score final), `Cancelled` (terminé sans score exploitable), `Unsettleable` (aucun résultat 3 jours après le coup d'envoi). |
| `home_score`, `away_score` | INTEGER | Score final (si `Completed`). |
| `scores_json` | TEXT | Score tel que reçu de l'API. |
| `result_at` | TEXT | Moment où le résultat a été enregistré. |
| `first_seen_at`, `last_seen_at` | TEXT | Première et dernière fois que l'API a listé le match. |

**`odds_snapshots`** : une capture des cotes d'un match à un instant.

| Colonne | Type | Description |
|---|---|---|
| `id` | INTEGER, clé | |
| `event_id` | TEXT → `events.id` | |
| `kind` | TEXT | `Morning` (capture du matin) ou `Closing` (cotes de clôture, moins de 30 min avant le coup d'envoi). |
| `captured_at` | TEXT | Heure de la capture. |

**`odds_prices`** : les cotes d'une capture, une ligne par bookmaker, marché et issue.

| Colonne | Type | Description |
|---|---|---|
| `snapshot_id` | INTEGER → `odds_snapshots.id` | |
| `bookmaker` | TEXT | Par ex. `winamax_fr`, `betclic_fr`. |
| `market` | TEXT | `h2h` (1N2, le seul marché collecté). |
| `outcome` | TEXT | Nom de l'équipe, ou `Draw` pour le nul. |
| `price` | REAL | Cote décimale. |
| `bookmaker_updated_at` | TEXT | Dernière mise à jour de ces cotes chez le bookmaker. |

Clé : (`snapshot_id`, `bookmaker`, `market`, `outcome`).

**`closing_captures`** : une ligne par match dont la clôture a été tentée (`attempted_at`) ou manquée
(`snapshot_id` vide si plus aucun bookmaker ne le cotait ; `missed` = 1 si la clôture n'a pas pu être prise à temps).

### Comptes et paris fictifs

**`accounts`** : le compte Manuel et un compte par stratégie et par bookmaker.

| Colonne | Type | Description |
|---|---|---|
| `id` | INTEGER, clé | |
| `name` | TEXT, unique | `Manuel`, ou `Stratégie · bookmaker` (`Outsiders v2 · winamax_fr`). |
| `kind` | TEXT | `Manual` ou `Strategy`. |
| `bookmaker` | TEXT | Bookmaker où le compte parie. |
| `strategy` | TEXT | Type de stratégie (`OddsGap`…), vide pour le compte Manuel. |
| `settings_json` | TEXT | Mise et paramètres de la stratégie, pour mémoire. |
| `created_at` | TEXT | |

**`cycles`** : les recharges de 100 €. Un compte a toujours exactement un cycle ouvert (`ended_at` vide).

| Colonne | Type | Description |
|---|---|---|
| `id` | INTEGER, clé | |
| `account_id` | INTEGER → `accounts.id` | |
| `number` | INTEGER | 1, 2, 3… par compte. |
| `deposit_cents` | INTEGER | Toujours 10000. |
| `started_at`, `ended_at` | TEXT | `ended_at` est rempli quand le compte, à sec, est rechargé. |
| `final_balance_cents`, `peak_balance_cents` | INTEGER | Solde final et plus haut solde, figés à la fin du cycle. |

**`bets`** : un pari, simple (1 sélection) ou combiné (2 sélections ou plus).

| Colonne | Type | Description |
|---|---|---|
| `id` | INTEGER, clé | |
| `account_id` | INTEGER → `accounts.id` | |
| `cycle_id` | INTEGER → `cycles.id` | Cycle pendant lequel le pari a été placé. |
| `placed_at` | TEXT | |
| `stake_cents` | INTEGER | Mise (euros entiers). |
| `bookmaker` | TEXT | Bookmaker dont les cotes ont été prises. |
| `status` | TEXT | `Open`, `Won`, `Lost`, `Refunded`. |
| `payout_cents` | INTEGER | Somme rendue au règlement (0 si perdu ; mise si remboursé). |
| `settled_at` | TEXT | |

La cote totale d'un combiné est le produit des cotes des sélections ; une sélection annulée compte pour 1.

**`selections`** : les issues jouées par un pari.

| Colonne | Type | Description |
|---|---|---|
| `id` | INTEGER, clé | |
| `bet_id` | INTEGER → `bets.id` | |
| `event_id` | TEXT → `events.id` | |
| `market`, `outcome` | TEXT | Comme dans `odds_prices`. |
| `price` | REAL | Cote figée au moment du pari. |
| `snapshot_id` | INTEGER → `odds_snapshots.id` | Capture d'où vient la cote. |
| `status` | TEXT | `Open`, `Won`, `Lost`, `Void` (annulée). |
| `void_reason` | TEXT | `Cancelled`, `Postponed` (reporté de plus de 48 h), `Unsettleable`, `TieWithoutDraw` (égalité dans un sport sans nul). |
| `settled_at` | TEXT | |

**`balance_movements`** : chaque mouvement de solde. Somme des `amount_cents` d'un cycle = son solde.

| Colonne | Type | Description |
|---|---|---|
| `kind` | TEXT | `Deposit` (+10000), `Stake` (négatif), `Winnings`, `Refund`. |
| `amount_cents` | INTEGER | Signé. |
| `account_id`, `cycle_id`, `bet_id`, `at` | | |

### Stratégies

**`strategies`** : les stratégies définies dans l'onglet Stratégies. Une modification change la ligne en place (les
paris gardent la cote et la mise de leur placement). Une nouvelle stratégie qui reprend le nom d'une stratégie archivée
reçoit le numéro de version suivant.

| Colonne | Type | Description |
|---|---|---|
| `id` | INTEGER, clé | |
| `name`, `version` | TEXT, INTEGER | Uniques ensemble. Le nom affiché ajoute « v2 », « v3 »… |
| `strategy` | TEXT | Type (classe C#), par ex. `OddsGap`. |
| `staking_mode`, `staking_value` | TEXT | `Fixed` (euros) ou `PercentOfBalance` (%), et la valeur. |
| `parameters_json` | TEXT | Paramètres et filtres, en JSON. |
| `created_at`, `archived_at` | TEXT | Archivée : ne parie plus. |
| `previous_id` | INTEGER → `strategies.id` | Version précédente (anciennes bases seulement : plus rempli). |

**`strategy_assignments`** : une stratégie sur un bookmaker. Clé (`strategy_id`, `bookmaker`) ; `account_id` est le
compte de ce couple ; `active` = 1 si la case est cochée.

**`strategy_decisions`** : une décision par compte et par capture du matin (`window_start`, prise à `decided_at`),
avec les nombres de propositions (`proposals`), paris placés (`placed`), refusés par la validation (`refused`), écartés
par les filtres (`filtered`) et d'échecs (`failed`).

**`strategy_log`** : le journal des stratégies, une ligne par proposition (`at`, `account_id`, `window_start`, `kind` :
`Placed`, `Refused`, `Filtered`, `Failed`), avec le `message` et le pari placé (`bet_id`).

### Fonctionnement du collecteur

**`app_settings`** : réglages changés depuis l'interface, en clé / valeur. `collection_mode` : `All`, `TwoWayOnly` ou
`Selected` (sports collectés, voir l'onglet Collecte).


| Table | Contenu |
|---|---|
| `api_calls` | Chaque appel à The Odds API (`at`, `kind` : `Sports`, `Events`, `MorningOdds`, `Scores`, `ClosingOdds`, `sport_key`), coût estimé (`estimated_cost`) et réel (`cost`), quota du mois utilisé et restant (`requests_used`, `requests_remaining`). |
| `morning_captures`, `morning_capture_sports` | Une capture du matin par fenêtre (`window_start` = 08:00 heure de Paris, `started_at`) et ses sports (`event_count` matchs, `captured_at` vide si pas encore capturé). |
| `collector_runs` | Chaque passe : `started_at`, `finished_at`, `outcome` (`Running`, `Succeeded`, `Failed`), `error`, `credits_spent`, `credits_left_today`, `requests_remaining`, `closing_enabled`. |
| `collection_gaps` | Les trous de collecte (`kind` : `MorningCaptureMissed`, `MorningCaptureLate`, `MorningOddsMissed`, `ScoresLost`, `ClosingMissed`), avec `detected_at`, `window_start`, `sport_key`, `event_id` et `detail`. |

## Exports CSV

Depuis l'onglet Comparatif, ou en ligne de commande :

```bash
dotnet run --project src/GamblingTool.Collector -- export bets paris.csv --from 2026-12-01 --to 2026-12-31 --format excel
```

```bash
dotnet run --project src/GamblingTool.Collector -- export odds cotes.csv --from 2026-12-01
```

- **Période** : jours en heure de Paris, bornes comprises ; sans `--from` ou `--to`, pas de limite de ce côté. Les
  paris sont filtrés sur `placed_at`, les cotes sur `captured_at`.
- **Formats** : `standard` (par défaut en ligne de commande) : virgule, point décimal, heures UTC ISO 8601, UTF-8.
  `excel` : point-virgule, virgule décimale, heures de Paris `2026-12-02 08:00:00`, UTF-8 avec BOM, pour Excel en français.

### `bets` : une ligne par sélection

Un combiné de 3 sélections donne 3 lignes, avec les colonnes du pari répétées. Pour compter les paris, dédoublonnez
sur `bet_id`.

| Colonne | Description |
|---|---|
| `bet_id`, `account`, `account_kind`, `strategy`, `bookmaker`, `cycle` | Pari, compte, type de stratégie, numéro de cycle. |
| `placed_at`, `stake`, `selection_count`, `total_odds` | Mise en euros, nombre de sélections, cote totale. |
| `bet_status`, `payout`, `net`, `settled_at` | Statut du pari, somme rendue, `payout − stake` (vides tant qu'il est en cours). |
| `selection_id`, `event_id`, `sport_key`, `sport_title`, `home_team`, `away_team`, `commence_time` | La sélection et son match. |
| `market`, `outcome`, `outcome_kind` | Issue jouée ; `outcome_kind` : `1`, `N` ou `2`. |
| `price`, `snapshot_id`, `snapshot_kind`, `snapshot_captured_at` | Cote figée et la capture d'où elle vient. |
| `closing_price`, `closing_line_value` | Cote de clôture du même bookmaker, et `price / closing_price − 1`. |
| `selection_status`, `void_reason` | Statut de la sélection. |
| `event_status`, `home_score`, `away_score` | Résultat du match. |

### `odds` : une ligne par capture, bookmaker et issue

| Colonne | Description |
|---|---|
| `snapshot_id`, `captured_at`, `snapshot_kind` | La capture : `Morning` ou `Closing`. |
| `event_id`, `sport_key`, `sport_title`, `home_team`, `away_team`, `commence_time` | Le match. |
| `bookmaker`, `bookmaker_updated_at`, `market`, `outcome`, `outcome_kind` | La cote : `outcome_kind` `1`, `N` ou `2`. |
| `price`, `implied_probability` | Cote et `1 / price`. |
| `event_status`, `home_score`, `away_score` | Résultat du match. |
| `outcome_result` | `won` / `lost` une fois le score connu, `void` si le match est annulé ou sans résultat, vide sinon. |

## Exemples de requêtes

Résultat et ROI par compte, sur les paris réglés :

```sql
SELECT a.name,
       COUNT(*)                                             AS paris,
       SUM(b.status = 'Won')                                AS gagnes,
       ROUND(SUM(b.payout_cents - b.stake_cents) / 100.0, 2) AS net_euros,
       ROUND(1.0 * SUM(b.payout_cents - b.stake_cents) / SUM(b.stake_cents), 4) AS roi
FROM bets b JOIN accounts a ON a.id = b.account_id
WHERE b.status <> 'Open'
GROUP BY a.name
ORDER BY roi DESC;
```

Écart avec la clôture des paris simples, par compte (positif : meilleure cote que le marché juste avant le match) :

```sql
SELECT a.name, COUNT(*) AS paris, ROUND(AVG(s.price / c.price - 1), 4) AS ecart_cloture
FROM bets b
JOIN accounts a ON a.id = b.account_id
JOIN selections s ON s.bet_id = b.id
JOIN odds_snapshots cs ON cs.event_id = s.event_id AND cs.kind = 'Closing'
JOIN odds_prices c ON c.snapshot_id = cs.id AND c.bookmaker = b.bookmaker
                  AND c.market = s.market AND c.outcome = s.outcome
WHERE (SELECT COUNT(*) FROM selections x WHERE x.bet_id = b.id) = 1
GROUP BY a.name;
```

Marge moyenne de chaque bookmaker sur les captures du matin (somme des 1/cote − 1, matchs à 3 issues) :

```sql
SELECT bookmaker, COUNT(*) AS matchs, ROUND(AVG(marge), 4) AS marge_moyenne
FROM (SELECT p.bookmaker, SUM(1.0 / p.price) - 1 AS marge
      FROM odds_prices p JOIN odds_snapshots os ON os.id = p.snapshot_id
      WHERE os.kind = 'Morning' AND p.market = 'h2h'
      GROUP BY p.snapshot_id, p.bookmaker
      HAVING COUNT(*) = 3)
GROUP BY bookmaker
ORDER BY marge_moyenne;
```

Mouvement des cotes entre le matin et la clôture, pour chaque issue (une cote qui baisse : le marché y croit plus) :

```sql
SELECT e.home_team || ' – ' || e.away_team AS match, m.bookmaker, m.outcome,
       m.price AS cote_matin, c.price AS cote_cloture, ROUND(c.price / m.price - 1, 4) AS variation
FROM odds_snapshots ms
JOIN odds_prices m ON m.snapshot_id = ms.id
JOIN odds_snapshots cs ON cs.event_id = ms.event_id AND cs.kind = 'Closing'
JOIN odds_prices c ON c.snapshot_id = cs.id AND c.bookmaker = m.bookmaker
                  AND c.market = m.market AND c.outcome = m.outcome
JOIN events e ON e.id = ms.event_id
WHERE ms.kind = 'Morning'
ORDER BY variation;
```

Crédits dépensés par jour (UTC) :

```sql
SELECT substr(at, 1, 10) AS jour, SUM(cost) AS credits, COUNT(*) AS appels
FROM api_calls GROUP BY jour ORDER BY jour DESC;
```

En Python, avec l'export des cotes : les cotes tiennent-elles leurs promesses ? On compare, par tranche de cote, la
probabilité implicite moyenne à la fréquence réelle de victoire :

```python
import pandas as pd

odds = pd.read_csv("cotes.csv")  # format standard
played = odds[odds.outcome_result.isin(["won", "lost"]) & (odds.snapshot_kind == "Morning")].copy()
played["tranche"] = pd.cut(played.price, [1, 1.5, 2, 3, 5, 10, 100])
print(played.groupby("tranche", observed=False).agg(
    cotes=("price", "size"),
    proba_implicite=("implied_probability", "mean"),
    frequence_reelle=("outcome_result", lambda r: (r == "won").mean()),
))
```
