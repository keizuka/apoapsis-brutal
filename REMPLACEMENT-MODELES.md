# Remplacement des modèles KSP

> Mis à jour le 2026-11-05. Les 182 pièces qui pointaient vers les modèles
> Bluedog Design Bureau (CC BY-NC-SA 4.0) ou FASA (sans licence) ont reçu un
> modèle généré par le projet : data/models/proc/<id>.glb, licence GPL v3.
> Générateur : tools/parts/generer.py. Planche de contrôle : tools/parts/apercu.py.
> Les fichiers d'origine restent en quarantaine dans
> ~/Projects/.apoapsis-quarantine-2026-11-04 (voir son MANIFEST.txt).
>
> **2026-11-05** : les 148 pièces `fasa_*` (définitions incluses) ont été
> supprimées du catalogue — leurs définitions venaient de `.cfg` FASA sans
> licence. Les familles historiques restent couvertes par les pièces maison
> (`mercury_*`, `gemini_*`, `atlas_*`, `titan_*`, `saturn_*`, `apollo_*`).

## Répartition

| Famille | Pièces | Traitement |
|---|---:|---|
| Apollo (CM, SM, LES) | 3 | coque conique, bouclier, hublots, SPS, tour de sauvetage |
| Mercury / Redstone / Atlas | 31 | capsules, réservoirs, moteurs, adaptateurs |
| Gemini / Titan / Agena | 24 | capsules, réservoirs, LR-87/LR-91, étages |
| Saturn / Apollo | 47 | réservoirs, moteurs J-2/F-1/H-1, plaques, adaptateurs |
| Sondes (Explorer, Pioneer, sous-satellites) | 20 | bus, antennes, instruments — variantes fasa retirées |
| Divers FASA (tours, pinces, panneaux solaires, flotteurs, ailerons) | 57 | **retiré du catalogue** |

## Ce qui reste à faire

- Révision visuelle pièce par pièce dans le VAB (les archétypes sont paramétriques,
  quelques cas rares peuvent mériter un réglage).
- Les décors de cockpit : gemini_capsule référence encore
  bluedog/gemini/gemini_poste en premier modèle de poste ; le fichier manquant fait
  retomber l'IVA sur le poste procédural (les panneaux capsules/gemini_panneaux
  existent toujours). À rebrancher si l'on veut l'intérieur détaillé.
- Les tuyères des moteurs générés utilisent les nozzles du JSON de la pièce quand
  elles existent, sinon la tuyère procédurale calculée d'après radius/height.

## Licence

Tous les modèles générés sont produits par le code du dépôt (numpy +
tools/navette/glb.py) : aucune ressource externe, donc GPL v3 ou ultérieure,
compatible avec la distribution du jeu.
