# Bruno fixtures

Collections in Bruno's OpenCollection YAML format (decision 43), for M8's reading tests and M9's round-trip tests. Git leaves these files byte for byte as committed (`.gitattributes`: no line-ending conversion), because `crlf.yml` and `bom.yml` are there on purpose.

**Pinned to:** the YAML that `@usebruno/filestore` 0.15.0 writes, the serializer that `@usebruno/cli` 4.4.0 and the Bruno app released alongside it on 24 November 2026 use. Its writer is the `yaml` 2.9.1 library with `lineWidth: 0`, `indent: 2`, plain strings where they can be plain, a blank line before each top-level block, sequences indented under their key, and `|-`, `|`, or `|+` blocks for text with newlines. The reading rules INU follows (defaults, which keys mean what, how plain numbers become text) are that version's `parseItem`, `parseFolder`, and `parseCollection`, and its CLI's collection walk (decision 82).

**How they were made.** `orders-api/` was written by hand, to the letter of filestore 0.15.0's `stringify*` source, because the session that wrote it couldn't run Bruno. The maintainer then opened it in Bruno and saved every request: nothing changed on disk (decision 86). Bruno showed an unknown error on the gRPC request, `realtime/orders-stream.yml`, which isn't looked into yet; INU doesn't send gRPC. If Bruno's output ever differs from a fixture, Bruno's output is the truth.

| Collection | What it holds |
|---|---|
| `orders-api/` | Bruno's own shape: collection and folder headers (one replaced lower down, one disabled), folder auth, `seq` ordering, a JSON body with scripts, variables, assertions, and docs, path parameters, request settings, form-urlencoded, multipart, and file bodies (with `forms/data/avatar.bin`), a GraphQL request with commented variables, a WebSocket and a gRPC request, and an `environments/` folder that isn't part of the tree |
| `hand-edited/` | What people write by hand: comments, `---` and `...`, flow mappings and sequences, single and double quotes and escapes, plain numbers and booleans (`1.0`, `0x1F`, `TRUE`, `~`), a folded body, `"false"` as a string setting, CRLF line endings, a byte order mark, Japanese folder and file names, an IPv6 URL, blocks Bruno doesn't write (`x-owner`, `x-team`, `http.retry`, `settings.cache`, `info.owner`), an `extensions.bruno.ignore` folder, `node_modules`, a `.yaml` file, and a Markdown file |
| `broken/` | One readable request beside files that each break one rule: a tab indent, an unclosed quote, no `info.type`, headers that aren't a list, a duplicate key, an unknown body type, an unknown request type, an empty file, and a folder whose `folder.yml` is malformed |
| `broken-root/` | A malformed `opencollection.yml`, which fails the whole open |
| `classic-bru/` | A `.bru` collection (`bruno.json`), which INU names and declines until M15 |
