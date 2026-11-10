# Contribuer

## Mettre en place

```sh
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$PATH"

tools/setup_spice.sh     # libcspice + noyaux NAIF
tools/setup_agc.sh       # libyaagc + Luminary/Comanche
tools/setup_terrain.sh   # relief du projet Godot (liens)
tools/setup_textures.sh  # albédos des corps
tools/setup_windows.sh   # uniquement pour construire sous Windows

dotnet build apoapsis.sln
dotnet test Apoapsis.Tests
dotnet run --project Apoapsis.Editor
```

Les quatre premiers scripts sont facultatifs : sans eux le jeu tourne (système
képlérien, relief procédural, pas d'AGC) et les tests concernés s'auto-désactivent.

Les shaders sont compilés au lancement par shaderc : modifier un `.vert`/`.frag`
ne demande pas de reconstruction.

## Avant de proposer un changement

- `dotnet test Apoapsis.Tests` doit passer (les tests dépendant de données
  absentes se sautent tout seuls).
- Si vous touchez aux modèles ou à la découpe des gouvernes, ajoutez ou adaptez
  un cas dans `Apoapsis.Tests/ModelTests.cs` : c'est ce qui attrape les
  régressions silencieuses du type « coque remplacée, gouvernes à zéro triangle ».
- Si vous touchez au rendu, mesurez avant/après avec `APOAPSIS_PROFIL=1`
  (temps moyens scène/interface/rendu dans la console) et dites-le dans le
  message de commit.

## Conventions de code

- Commentaires, noms de types et messages de commit **en français**, sans accents
  dans les messages de commit (même style que l'historique).
- `Apoapsis.Render` ne référence pas `Apoapsis.Core` : gardez les doubles côté
  Game et les floats côté Render.
- Les positions du monde sont relatives à la caméra ; ne mélangez pas les
  repères (monde en km, pièces en m, cabine autour de l'œil).
- Une donnée qui change (pièce, plan, planche) va dans `Apoapsis.Core/Data` et se
  recharge à chaud quand c'est possible ; un binaire (modèle, relief, texture)
  va dans `data/` et n'est pas versionné.

## Publier

```sh
tools/publier.sh <version> [--complet] [--donnees] [--windows] [--sans-verif]
```

Incrémentez `Apoapsis.Game/DataPack.cs` (`Version`) dès que le contenu de
`data/` change : le jeu s'en sert pour proposer la mise à jour du paquet de
données. Le numéro doit correspondre au nom de l'archive
`apoapsis-brutal-donnees-<n>.zip`.

## Licences

Le code est sous **GPL v3 ou ultérieure**. Tout asset ajouté doit être
compatible : domaine public, CC0, CC BY (avec crédit dans `ATTRIBUTION.md`)…
Pas de CC BY-NC-SA, pas de licence inconnue — voir `REMPLACEMENT-MODELES.md`
pour la procédure de remplacement des modèles retirés.
