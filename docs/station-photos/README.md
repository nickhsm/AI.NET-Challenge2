# Station photos: Azure Blob Storage

Azure Blob Storage hosts the public station images used by TicketService. The API does not upload, proxy, or download them. It reads the station-to-image mapping and credits from the embedded [catalog](../../backend/TicketService.API/StationPhotos/Catalog.json) and returns direct HTTPS URLs to clients. Wikimedia Commons is the source of the approved photos, not a runtime dependency.

## Demo storage

- Storage account: `nhticketservicebot`
- Container: `images`
- Base URL: `https://nhticketservicebot.blob.core.windows.net/images/`
- Shared fallback: `belgian-station-placeholder.png`

Keep this container limited to public images. The client must be able to read a blob by URL without signing in; anonymous container listing is not needed. If permitted by the storage account and school policy, Azure's **Blob** access level is sufficient. Uploads require an authorized account. Keep storage keys and SAS tokens out of code and API responses. See [Microsoft's anonymous-read configuration guide](https://learn.microsoft.com/en-us/azure/storage/blobs/anonymous-read-access-configure).

## Publish or replace an image

1. Start from the approved review outcome. Download the exact reviewed Commons file, verify its checksum, and keep its source, author, license, requested attribution, and any changes. Do not upload a rejected or unreviewed candidate.
2. In Azure Portal, open **nhticketservicebot → Containers → images → Upload**. Put the file at the container root, with the exact catalog filename and the correct `image/jpeg` or `image/png` content type. Station photos use the station ID suffix plus the file extension, for example `S8811007.jpg`.
3. For each new or changed URL, verify a read without credentials. This example checks the placeholder; substitute the uploaded filename:

   ```sh
   curl --fail --silent --show-error --range 0-4095 --output /dev/null \
     --write-out '%{http_code} %{content_type} %{size_download}\n' \
     'https://nhticketservicebot.blob.core.windows.net/images/belgian-station-placeholder.png'
   ```

   Expect `206` with the matching image type and a nonzero byte count. For a batch, also reconcile filenames and sizes against the approved list.
4. Update [the catalog](../../backend/TicketService.API/StationPhotos/Catalog.json) by the full GTFS station ID, then rebuild and test TicketService. Store the filename and credit for an approved photo; use a `null` catalog entry for an eligible station assigned the placeholder. Leave out-of-scope stations out of the catalog.

`GET /api/journeys` returns `departurePhoto` and `arrivalPhoto` for the first and final stations, not for changes or intermediate stops. An approved photo has a credit object; the shared placeholder has no credit; an out-of-scope endpoint has no photo. Clients displaying an approved photo should show its credit and link to the source and license where supplied.
