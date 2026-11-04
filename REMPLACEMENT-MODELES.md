# Remplacement des modèles KSP

> Mis à jour le 2026-11-04 (soir). Les 182 pièces qui pointaient vers les modèles
> Bluedog Design Bureau (CC BY-NC-SA 4.0) ou FASA (sans licence) ont reçu un
> modèle généré par le projet : data/models/proc/<id>.glb, licence GPL v3.
> Générateur : tools/parts/generer.py. Planche de contrôle : tools/parts/apercu.py.
> Les fichiers d'origine restent en quarantaine dans
> ~/Projects/.apoapsis-quarantine-2026-11-04 (voir son MANIFEST.txt).

## Répartition

| Famille | Pièces | Traitement |
|---|---:|---|
| Apollo (CM, SM, LES) | 3 | coque conique, bouclier, hublots, SPS, tour de sauvetage |
| Mercury / Redstone / Atlas | 31 | capsules, réservoirs, moteurs, adaptateurs |
| Gemini / Titan / Agena | 24 | capsules, réservoirs, LR-87/LR-91, étages |
| Saturn / FASA Apollo | 47 | réservoirs, moteurs J-2/F-1/H-1, plaques, adaptateurs |
| Sondes (Explorer, Pioneer, sous-satellites) | 20 | bus, antennes, instruments |
| Divers FASA (tours, pinces, panneaux solaires, flotteurs, ailerons) | 57 | archétypes dédiés |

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
