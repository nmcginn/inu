# Insomnia fixtures

Insomnia v4 exports for M13c's import (decision 154), and the collections INU's import makes of them, which the import is held to byte for byte (`InsomniaImportTests`).

**Pinned to:** Bruno's import as `@usebruno/converters` 0.26.0 (`insomnia-to-bruno.js`, `env-utils.js`) converts an export, and Bruno's app writes it (its `renderer:import-collection` handler in `bruno-electron/src/ipc/collection.js` on `main`, 18 December 2026: environments in `environments/`, a folder file only for a folder whose converted root is named), through `@usebruno/filestore` 0.15.0's `stringifyEnvironment` and the request writers, and `@usebruno/lang` 0.42.0's `jsonToEnv` and `jsonToBru`. These are the versions M13b's Postman fixtures are pinned to (`fixtures/postman/README.md`).

| Export | What it holds |
|---|---|
| `orders-api.insomnia.json` | A workspace with a base environment (a number, a boolean, a nested object with an array, a multi-line value, an empty value), a sub-environment that overrides one value, and one with an empty name. A folder with two requests of one name, a sub-folder with a custom method (`PURGE`) and Basic auth, and a request whose text body has `{{ _.name }}`. At the root: a request before the folder in the export (so the folder still comes first), a GraphQL request with a nested variables object, a form with a disabled field, a multipart form with a file field, an XML body, a GET with a JSON body, a request named with `:` and `?` (sanitised in its file name), a request with API key auth (No Auth, reported), a request with a file body (no body, reported), a request with text but no type (dropped, reported), and a request with a description and a setting INU doesn't read (reported) |
| `reported.insomnia.json` | Everything Bruno's import leaves out, each a line of the report: a second workspace, a second base environment, a gRPC request, a WebSocket request, a cookie jar with a cookie, a request with no method (skipped), a request whose folder isn't in the export, OAuth 2.0 auth, a request's description and settings, and two environments of one name (the second written as `Dup (1)`) |

`expected/<export>/yml/` and `expected/<export>/bru/` are the collection folders the import writes, in each format. Git keeps no empty folder, so the folder that has no requests (`Empty` in no fixture) is covered by a test instead.

**How they were made.** INU wrote them, and each was then read against the source above. The session's auto mode refused running Bruno's packages under Node, so nothing here was run in Bruno, as M13b's were not (decision 153). Where the source says INU must differ from Bruno's importer, the differences are in the report and in decision 154, and the fixtures show them.

**Where INU differs from Bruno's importer, on purpose.**

- A request in a folder is written once. Bruno's converter writes each one twice: its `createFolderStructure` concatenates a folder's requests onto the same list it already has them in, so the second copy is `Name (1)`. The report says so once per collection.
- A folder gets no `folder.yml` or `folder.bru`: Bruno's handler writes one only when the converted folder has a `root` with a name, and Insomnia's converter gives none. The folder is still made as a directory. If Bruno's app writes one, `ImportedFolder.WritesFolderFile` is the one place to change.
- Auth other than Basic and Bearer (API key, OAuth 2.0, digest, and the rest) has no equivalent in Bruno's importer, which drops it without a word; INU says so, and the request has No Auth.
- A second environment of a name that's taken is written as `Name (1).yml` (or `.bru`), where Bruno's handler writes one over the other.

**Checking them against Bruno.** In Bruno's app, Import Collection → Insomnia, choose `orders-api.insomnia.json`, any empty folder, and OpenCollection (YAML), then do it again choosing Bru. Then `diff -r` each new folder against `expected/orders-api/yml` and `expected/orders-api/bru`. The differences should be exactly the ones listed above: a `(1)` copy of each request in a folder, and folder files Bruno writes that INU doesn't. Any other difference is Bruno's truth and a bug in `InsomniaExport.cs` or the writers it calls.
