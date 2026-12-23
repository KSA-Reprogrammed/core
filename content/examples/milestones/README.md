# Customize milestones

The campaign reads its milestone catalog when the mod starts. The same definitions drive awards, exploration goals, the Records and Bodies tabs, the feed, and award toasts.

## Install an overlay

1. Start the game once with the mod, then exit.
2. Find the mod's own `KSA-Reprogrammed` folder beside the game's `saves` folder (not the one in `mods`, which an update replaces). In MENU OPTIONS, "Open the log folder" opens a folder inside it.
3. Create a `milestones` subfolder there. Copy [30-lunar-survey.json](30-lunar-survey.json) into it and start the game again.
4. Choose a system whose moon ID is `Luna`, such as SolLite, to try the sample. In a system with a different moon ID, change the sample's `Body` and the key under `Destinations` to match. Body IDs are case-sensitive.

The sample renames the first trip to space and changes its passive payout. It removes the ocean-depth record and adds an altitude track around Luna with marks at 100, 225, and 280 km. Once Luna has been reached and the entry requirements are met, Exploration can offer the first survey tier. A flight can earn it passively before the offer appears.

Remove the overlay file and restart to restore the baseline. An update of the mod leaves the overlay files, and any `milestones.json` replacement, as they are.

## Author a catalog

The shipped [milestones.default.json](../../milestones.default.json) shows every stock definition. Copy it to the `KSA-Reprogrammed` folder beside `saves` as `milestones.json` to replace the entire baseline. To change only part of the list, place a JSON overlay in the `milestones` subfolder. Files load in filename order, so numbered prefixes make the layering explicit. The game logs and skips malformed files, then continues with the other valid layers.

| Overlay field | Operation |
|---|---|
| `Add` | Adds complete definitions with new IDs. |
| `Replace` | Replaces complete definitions whose IDs already exist. Copy the original definition and edit the fields you want to change. |
| `Remove` | Removes the listed IDs from this installation. Already earned entries stay in the timeline and feed. |
| `Destinations` | Sets positive destination weights by exact body ID. These affect exploration target order and funds calculations that use weights. Use `null` in an overlay to clear an earlier milestone weight and restore the usual fallback. |

Use stable, case-sensitive IDs. They start with an ASCII letter and can also contain digits, periods, underscores, and hyphens. Keep an existing ID when changing its title, wording, or payout. Use a new ID for a separate achievement.

Set `Event` to a supported game event from the shipped file. You can define several achievements for one event with different IDs and filters. Set `Scope` to `Global` for one award across a campaign or `PerBody` for a separate award at each qualifying body. The default scope is `PerBody`. Omit `Body` to match any body, use `@home` or `@away`, or supply an exact body ID. `Requires` can combine `Surface`, `Ocean`, `Atmosphere`, and `NonStar` with commas. `Crewed` can be true or false to filter by crew. Either setting requires an event that reports a known crew status. Omit the field for events that may lack it, such as science credited without an identified vessel.

`Title` labels the achievement. `ShortTitle` fits the body table, `Objective` labels a contract goal, and `Headline` appears when it is earned. Put `{body}` in an objective or headline and `{value}` in a record headline. If you change a shipped headline, remove its `HeadlineKey` so an installed translation does not take precedence. Check `HomeHeadline` and `HomeHeadlineKey` for any separate home wording.

`PassiveReward` specifies the payout before campaign options, strategies, and the normal reputation curve. On records it is the total spread across the configured tiers. Record `Thresholds` must increase strictly and use metres or metres per second. `ContractBase` supplies the amount before the exploration contract applies its prestige, destination, and advance factors. Definitions can also use `HomeScore` and `OtherScore` to scale the standard reward formula.

`ToastTitle` optionally sets a short message for the flight HUD. Use `{body}` for the observed body. Records show their measured value in the instrument counter and use `Title` by default. Other achievements default to their full headline.

## Configure exploration offers

Set `Intro` on home-applicable one-shot achievements you want completed before the generator starts. The generator reads this list from the active catalog. Milestone goals in written contract packs refer to an achievement ID in `Kind` plus an optional `Body` and `Tier`. With no goal body, an exact body in the definition supplies the target. For other per-body definitions, the goal defaults to home. If an achievement is removed or no longer applies at the target, its incomplete contracts disappear without a penalty.

Add one or more objects to `Exploration` when you want an achievement to be offered as a generated goal. Omitting `Exploration` still allows passive awards.

| Rule field | Effect |
|---|---|
| `At` | Limits offers to `Home`, `Away`, or `Any`. Definition filters still apply. |
| `Rank` | Lower positive ranks are considered first at bodies already reached. |
| `UnreachedRank` | Makes the goal eligible for a first-visit offer. Lower positive ranks win at the same destination. |
| `Block` | `Always` pauses first-visit offers while this goal is pending. `NearHome` applies that pause at home and its moons. The default is `Never`. |
| `Gate` | Applies the campaign's `Eva`, `Rendezvous`, or `Docking` unlock. |
| `CrewedVisit` and `AllHomeMoons` | Require an earlier crewed achievement at the destination or an earlier achievement at each direct moon of home, respectively. |
| `Requires` | Names a one-shot achievement that must already be in the ledger. A per-body prerequisite is checked at the target. A removed prerequisite leaves the rule unavailable until the rule is updated. |
| `Complements` and `Order` | List eligible companion achievement IDs and set the order of goals in a bundle. Companion goals must already meet their own gates and prerequisites before the offer is drawn. |
| `Deferred` and `DeferWithAtmosphere` | Keep a goal for later offers when no main goals are available. The second setting defers it only on a body with an atmosphere. |
| `RecordTier` | Selects the positive threshold number targeted by a record offer. Omit it for a one-shot goal. |

The game supplies the active system and home body. Exact body filters apply only where that ID exists. A mission in progress keeps its original contract payout while a regenerated offer uses current data. The milestone ledger keeps the rewards already paid.
