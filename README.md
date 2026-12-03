# SpaceFamilyServer

Cette API transforme une page de circulaire d’épicerie en données exploitables. À partir d’une image, elle extrait les produits, les formats, les prix et les conditions des promotions. Elle peut aussi retrouver les images de la circulaire courante d’un détaillant sur Circulaires.com.

## Fonctionnement

1. **Trouver les pages.** À partir du nom d'une épicerie, par exemple `maxi`, le service parcourt la version image de sa circulaire avec **AngleSharp** et renvoie les liens d’images trouvés.
2. **Analyser une page.** On envoie un fichier JPEG, PNG ou WebP à l’API. Le serveur transmet l’image à l’API d’OpenAI avec un schéma JSON strict, puis normalise les unités.
3. **Exploiter le résultat.** La réponse contient les métadonnées du circulaire. Pour une offre comme « 2 pour 5 $ », le schéma prévoit de conserver le texte de la promotion dans `priceText` et de laisser `price` à `null`.

## Routes HTTP

| Route | Entrée | Résultat |
| --- | --- | --- |
| `GET /api/flyers/{storeSlug}/flyer-images` | Nom de l'épicerie, ex: `maxi` | `storeSlug`, `versionImageUrl`, `imageUrls` et `pagesVisited`. |
| `POST /api/flyers/parse` | Requête `multipart/form-data`, champ `Image`. Formats JPEG, PNG ou WebP. Limite de 15 Mio pour la requête. | `metadata`, `items` et `warnings`. Chaque article peut inclure le prix, l’unité, le format, la promotion et un indice de confiance. |
| `GET /health` | Aucune | État du processus API. |


- [FlyersController.cs](spacefamilyserver.API/Controllers/FlyersController.cs) définit les routes et valide les fichiers reçus.
- [FlyersScraperService.cs](spacefamilyserver.API/Services/FlyersScraperService.cs) parcourt les pages HTML et déduplique les liens d’images.
- [FlyerParserService.cs](spacefamilyserver.API/Services/FlyerParserService.cs) définit le schéma d’extraction, appelle OpenAI et normalise la réponse.

L’application mobile Espace Famille gère les publications et l’épicerie directement avec Firebase.
