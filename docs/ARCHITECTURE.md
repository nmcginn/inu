# Architecture

## Shape

*As built. Update in every PR that adds, moves, or removes a module. Entries marked (planned) don't exist yet; the milestone that adds each one moves it into the tree.*

```
Inu.slnx
global.json                 # .NET SDK 10.0.115, rollForward latestFeature (decision 21)
Directory.Build.props       # net10.0, Nullable, warnings as errors, latest-recommended analyzers,
                            # IsAotCompatible + trim/AOT/single-file analyzers, Version (decision 21)
Directory.Packages.props    # every package version, pinned in one place
.editorconfig               # formatting and code style that `make check` verifies
.gitattributes              # every text file checked out with LF, Windows included (decision 75)
Makefile                    # help (the default), run, run-cli, check, format, perf, bench, publish-aot, package,
                            # footprint, for this machine's RID unless RID= says otherwise (decision 140)
.github/workflows/          # ci.yml: Linux on every pull request, Windows too on master and by hand (116);
                            #   release.yml: one platform's build, called by ci.yml. Only functional failures fail
                            #   them; timings report (decision 93)
scripts/                    # bash, run by the Makefile and by CI on every platform (Git Bash on Windows):
  publish-aot.sh            #   NativeAOT builds of both binaries for one RID; fails on any warning (decision 5)
  package.sh                #   the install layout and its archive, then checks the packaged inu runs and finds
                            #   SQLite, through a symlink too (decision 72)
  timing-report.sh          #   the tests' recorded timings as CI's summary table and warnings (decision 93)
packaging/
  macos/Info.plist          # INU.app's bundle description; version and minimum macOS filled in by package.sh
src/
  Inu.Core/                 # pure: no UI, no console, no static mutable state, no ambient clock.
    ProductInfo.cs          #   name and version, shared by both front ends
    Http/                   #   the request engine (decisions 27-29, 56):
      RequestSpec.cs        #     what the user specified: method, URL, ordered HttpHeader lines, body
      RequestDefaults.cs    #     curl's visible defaults (Host, User-Agent, Accept, Content-Length)
      RequestUrl.cs         #     URL -> host, port, Host authority, request target (hand-parsed)
      RequestEngine.cs      #     DNS (IHostResolver), socket, SslStream, write, read, redirects, timing;
                            #     takes SpillSettings for bodies over 8 MB (decision 69)
      RequestWriter.cs      #     the exact request-head bytes, or why the request can't go as written
      HttpMethods.cs        #     RFC 9110's methods as the window lists them; a token check, and why one isn't (decision 149)
      ResponseReader.cs     #     status line, header lines as received, length/chunked/close framing
      ContentDecoder.cs     #     gzip, deflate, br, a part at a time; anything else left as received, with a note
      MessageBody.cs        #     a response body: bytes, or a temporary or history file read by offset (decision 69)
      BodyBuffer.cs         #     memory up to 8 MB, then a temporary file; TempFileFailed when it can't be written
      SpillSettings.cs      #     the temporary folder (inu under TMPDIR/TEMP), the threshold, leftovers (decision 70)
      RedirectRewriter.cs   #     the next hop's request when following a redirect
      SendResult.cs, Exchange.cs, ReceivedResponse.cs, PhaseTimings.cs, SendOutcome.cs, SendOptions.cs
      SensitiveHeaders.cs   #     Authorization, Proxy-Authorization, Cookie: redacted from --json-result
      MediaTypes.cs         #     JSON media types and curl's NUL-byte binary test, shared by both front ends (decision 57)
      ProxySettings.cs      #     which proxy each hop uses (decision 56): per scheme, no_proxy, -U credentials
      ProxyEnvironment.cs   #     curl's proxy variables and precedence, under an override (-x, or the GUI's
                            #     setting) and --noproxy and -U: both front ends' one resolution (decisions 56, 63, 98)
      ProxyAnswers.cs       #     the words both front ends use when a proxy, not the server, answered 407
      ProxyServer.cs        #     a proxy address parsed as curl parses it; ToString never shows credentials
      NoProxyList.cs        #     curl's no_proxy matching: names, domain suffixes, *, IPs and CIDR
      ProxyConnect.cs, ProxyTunnel.cs  # the CONNECT request for https:// through a proxy, and its record
    Bodies/                 #   what a response body looks like to a person (decisions 66, 67), shared by both front ends:
      BodyPresenter.cs      #     preview or full, pretty or raw, long lines cut, the line and 8 MB caps, hex; ByteSize
      JsonFormatter.cs      #     indentation that copies every token's bytes; colours passed in; output limits;
                            #     a body in a file read in chunks, or written straight to a stream (decision 71)
      Utf8Text.cs           #     where UTF-8 can be cut without splitting a character
      BodyCharset.cs        #     BOM, then the Content-Type charset (code pages asked directly), then UTF-8
      HexDump.cs            #     hexdump -C layout
      BodyFileName.cs       #     the name "save to file" suggests
    Storage/                #   IFileSystem, and PhysicalFileSystem: the only Core type that touches the disk (decision 50);
                            #   files read by offset, and temporary files gone when closed or the process ends (decision 70);
                            #   a folder's files listed with their size and last-write time (FileStamp, decision 96)
    Settings/               #   SettingsStore: a `settings` table in the history database, one JSON value per row
                            #   (decisions 100, 109), the GUI writing only the rows changed since it read them
                            #   (SettingsBaseline, decision 151): keep-full-bodies, open collections, the proxy mode and address,
                            #   the GUI's theme (ThemePreference: system, light, dark; decision 119); each collection's
                            #   chosen environment, INU's global variables, and secrets' values (decision 127); the
                            #   OAuth 2.0 profiles `inu send --oauth2-profile` uses (decision 132);
                            #   an earlier INU's settings.json moved in once by the GUI, read where it is by the CLI
    Auth/                   #   OAuth 2.0's client-credentials grant, for both front ends (decision 133):
      OAuth2ClientCredentials.cs  # the grant filled in (token URL, client, scope, where the token goes), the
                            #     token cache's key, and a token as kept
      OAuth2Tokens.cs       #     a kept token, a refresh, or a new one, through the engine with the request's
                            #     proxy and -k; the token and refresh requests as Bruno builds them; failures as values;
                            #     FetchAsync, a new token on request, and Describe, what's kept in words (decision 136)
      OAuth2TokenStore.cs   #     IOAuth2TokenCache (get, save, forget), and the `oauth2_tokens` table in the history
                            #     database beside settings; OAuth2TokenCaches (none, and read-only for INU_NO_HISTORY)
      QueryStrings.cs       #     qs.stringify's form body, and URLSearchParams.append on a URL kept as written
      OAuth2Profile.cs      #     a named client-credentials client kept in INU (decision 132), as the grant it asks
                            #     with; OAuth2Profiles: finding one by name, the names there are, what can't be kept
    Curl/                   #   curl's arguments, for `inu send` and a command pasted into the window (decisions 41, 138):
      SendOptionTable.cs    #     the supported subset, and every refused curl option with its hint
      SendArguments.cs      #     argv -> what each option said (bundles, attached values, refusals by name), for
                            #     inu send, inu run, or a paste (ArgumentsFor), whose messages differ
      RequestBuilder.cs     #     -> RequestSpec + SendOptions: curl's defaults and order, -H forms, -d/@file/@-,
                            #     -u and --bearer (curl's --oauth2-bearer) as Authorization (decision 131), and
                            #     --oauth2-profile's place for its token (decision 132); @file through IFileSystem,
                            #     @- from stdin the caller read (CurlInputs)
      ShellWords.cs         #     a pasted command split as bash or zsh, PowerShell 7.3, or Command Prompt and the C
                            #     runtime would split it; nothing expanded or run; where the command ends
      CurlPaste.cs          #     pasted text -> the request inu send would build, and a note for each thing a tab
                            #     does differently from a terminal
    GraphQL/                #   GraphQL for the query editor (PLAN §4.8, decision 137), hand-written, no dependency:
      GraphQLLexer.cs       #     the spec's tokens for an editor: never throws, reads any text, a bad token is a token
                            #     saying why; Bruno's {{variables}} as placeholders where a value goes
      GraphQLSyntax.cs      #     the executable document as written, every node with its offsets; GraphQLDiagnostic
      GraphQLParser.cs      #     the document, or its first syntax error with line and column (GraphQLText), as
                            #     graphql-js stops at the first; held to Hot Chocolate's parser over a corpus
      GraphQLValidator.cs   #     graphql-js's rules and messages: the document's own (fragments, variables, names),
                            #     and with a schema, fields, arguments, values, directives, and fragment types
      GraphQLCompletions.cs #     suggestions at a caret, from the tokens before it (a half-typed query still gets them);
                            #     and the same walk telling what the name at a caret documents (decision 147)
      GraphQLDocs.cs        #     the docs pane's places, its pages and searches as rows of styled spans, and where
                            #     F1 lands (decision 147)
      GraphQLMarkdown.cs    #     a description's inline Markdown as spans; web links only for http and https
      GraphQLSchema.cs      #     the schema read from an introspection answer (JsonDocument), never thrown on
      GraphQLIntrospection.cs # graphql-js 16's introspection query, the request built from a prepared one (its
                            #     headers and auth, POST, JSON) or a plain tab's (its headers as typed, M30), its
                            #     answer read with failures as sentences and packed to keep; GraphQLSchemaCache,
                            #     schemas by endpoint and environment (a plain tab's by its URL alone), in memory,
                            #     reading a kept one from the store the first time a tab asks (decision 148)
      GraphQLSchemaStore.cs #     IGraphQLSchemaStore (get, save, forget), and the `graphql_schemas` table in the
                            #     history database: each introspection answer as received, deflated, a size cap
                            #     dropping the oldest fetched, an unreadable row forgotten with a note (M33)
      GraphQLRequestBody.cs #     the body a GraphQL request sends, one builder for collection and plain tabs alike
                            #     (decision 142), and its reader, telling a GraphQL body from any other JSON; a look
                            #     at a body's start that rules GraphQL out unread, and the operation a history row
                            #     is called by (decision 146)
    Handoff/                #   the `inu open` pipe, the only channel between the front ends (decision 81):
      OpenMessage.cs        #     `open <id>\n`, answered `ok\n`; nothing else parses
      OpenEndpoint.cs       #     where it listens: `inu-<user>` on Windows, inu.sock in the history directory elsewhere
      OpenClient.cs         #     the CLI's side: deliver an id, or say nothing listens or why it failed
      OpenListener.cs       #     the GUI's side: one listener per user, one connection at a time, 2 s each
    History/                #   the shared history store (decisions 48, 49):
      HistoryStore.cs       #     save (bodies hashed and copied a part at a time, one transaction, retention), list
                            #     with filters (and each request body's hash, when asked), get one entry (bodies over
                            #     8 MB read from their files), and small bodies read by hash, tested on their start
                            #     first, for telling one kind from another across a list (decision 146)
      HistoryWatcher.cs     #     one held read connection; PRAGMA data_version says when to look, and the newest entry
                            #     and the count whether history (not a setting) changed (decisions 60, 109)
      HistorySchema.cs      #     the SQLite tables and triggers, schema version 1 (settings add their own table, 109)
      HistoryDetail.cs      #     the per-entry JSON: options, request, every hop (Utf8JsonWriter / JsonDocument)
      HistoryLocation.cs    #     the platform data directory
      HistoryIds.cs         #     what an id looks like (1 to 32 of 0-9a-f), checked before an id from outside is used
      HistoryRecord.cs, HistoryEntry.cs, HistoryQueries.cs, HistoryStoreOptions.cs, HistoryNames.cs
    Collections/            #   Bruno collections (decisions 43, 82, 83, 118, 121, 123):
      ICollectionFormat.cs  #     a format on disk, and CollectionFormats: open a directory in whichever it's in (YAML,
                            #     then .bru); whether an open one's files changed, listing them and reading none, and
                            #     reading it again with every unchanged request taken from the last read (decision 96)
      DirectoryLayout.cs    #     the walk both formats share, as Bruno's CLI walks: folders, requests, the ignore list,
                            #     Bruno's order, broken files as rows, snapshots and reading again (82, 96, 118)
      CollectionModel.cs    #     CollectionTree (and its request files' extension, 121), folders, requests, broken files with
                            #     file/line/column, unknown blocks; every file's text kept exactly;
                            #     CollectionSnapshot, every file's stamp as listed before it was read (decision 96)
      CollectionRequestPreparer.cs  # a request and its folders -> PreparedRequest: rows, body bytes, options, notes;
                            #     FormUrlEncoding (URLSearchParams), JSON as JSON.stringify writes it; whether two
                            #     prepared requests send the same (decision 96); the headers a collection tab shows
                            #     read-only above the request's own (decision 117); omitHeaders leaving out
                            #     INU's defaults (decision 120); Basic, Bearer, and API key auth, the request's
                            #     or inherited as Bruno's mergeAuth picks it, and the secrets they add (decision 130);
                            #     OAuth 2.0's client-credentials grant filled in, and its token put where it goes (133)
      VariableResolver.cs   #     {{variables}} filled in as Bruno's interpolate fills them: request, folders, environment,
                            #     collection, INU's globals; nested, typed, object paths, process.env; what can't be
                            #     (undefined, loops, generated values, empty secrets) left as written and listed
                            #     (decisions 123, 127); VariableSources, the environment, --env-var, INU's stored
                            #     variables, and the process's environment
      UndefinedReferences.cs  #   which {{references}} in a field's text leave a name nothing sets, from a prepared
                            #     request's variables, for a front end to mark where they're written (decision 128)
      StoredVariables.cs    #     INU's own: global variables, and secrets' values by collection folder and environment
                            #     (decisions 126, 127), kept in the settings table, read by both front ends
      CollectionEnvironments.cs  # environments/: listing, and loading one as Bruno's CLI does, extends followed (123)
      DotEnv.cs             #     a collection's .env, as dotenv 16 reads it, for {{process.env.NAME}} (decision 123)
      CollectionRun.cs      #     `inu run` in Core: the collection above a file, its environment, the request prepared (123)
      CollectionRequestContent.cs  # what a collection tab edits and Save writes: method, URL, own headers and
                            #     parameters, body by type, auth, settings (decisions 105, 135); CollectionParams, the
                            #     parameters table and the URL kept in step as Bruno's pane keeps them (decision 117)
      CollectionAuthModes.cs  #   the auth modes a tab edits (none, inherit, Basic, Bearer, API key) and Bruno's names for
                            #     every mode; what each format reads back for a tab's auth (decision 135)
      NewHttpRequest.cs     #     a request to write as a new file: what a saved history entry can hold (decision 91),
                            #     or a new request's inherited auth (decision 95), HTTP or GraphQL (decision 139)
      HistoryPromotion.cs   #     a history entry -> NewHttpRequest: defaults left out, and omitHeaders for those it went
                            #     without (decision 122), the body type whose bytes match (a file body for bytes that
                            #     aren't UTF-8, decision 107), secrets as {{variables}}, notes for what a collection
                            #     request can't say (decision 92)
      CollectionSaver.cs    #     find the collection and folder, write a new file without replacing any (and a body
                            #     that isn't text under the root's data/, taken back if the save fails, 107), read it
                            #     back, prepare it, and list every difference from the entry (decision 92); a name's
                            #     problems and a suggested name, for the GUI (decision 94); a name's file name (95)
      CollectionEditor.cs   #     create (HTTP or GraphQL), rename, move, and save a request, one file each: a file
                            #     changed on disk since it was read, or not UTF-8, is left alone; an edit is read back
                            #     before it counts, and a move undone if the write after it fails (decisions 95, 117, 139)
      RequestFiles.cs       #     the format's half of writing, for the editor and saver: a new file, a name or seq
                            #     set, a tab's edits, reading back, and what the format can't hold (YAML or .bru, 121)
      RowAlignment.cs       #     the longest run of rows that read the same, for both formats' edits in place (117)
      Yaml/                 #     the hand-written YAML reader: nodes with positions, the kept source, located errors;
                            #     YamlCoreSchema, plain values as JavaScript's String() makes them; YamlScalarWriter,
                            #     a string as the yaml library Bruno uses writes it (decision 91)
      OpenCollection/       #     OpenCollectionFormat (the walk, Bruno's order and ignore rules),
                            #     OpenCollectionReader (request, folder.yml, opencollection.yml), and
                            #     OpenCollectionWriter (a new request file, laid out as Bruno lays it out), and
                            #     OpenCollectionEdits (info.name and info.seq, and a tab's edits, set in a file's own
                            #     text: values in place, list rows aligned and changed one by one, the rest kept, 117)
      Bru/                  #     classic .bru (decisions 118, 121): BruParser, @usebruno/lang 0.42.0's grammars
                            #     by hand, located errors, every block's and pair's place in the text; BruReader, blocks
                            #     into the model as filestore 0.15.0 reads them; BruFormat, bruno.json and
                            #     collection.bru at the root; BruWriter, a new file as jsonToBru writes it; BruEdits,
                            #     a name, seq, or tab's edits set in a file's own text, blocks added in Bruno's order;
                            #     BruLimits, what a .bru file can't hold, found by reading it back; JsText,
                            #     JavaScript's trim, Number(), and parseInt; BruEnvironmentReader, envToJson's
                            #     grammar for environments/*.bru (decision 123)
                            #   (planned: GraphQL schema logic M12)
    Import/                 #   another tool's export as a new Bruno collection (M13b, decision 153; Insomnia, M13c,
                            #   decision 154):
      ImportTree.cs         #     the collection in the shape Bruno's converter gives it (names unique per folder,
                            #     values as strings, each item's seq), and ImportNote, a line of the report
      ExportReader.cs       #     either export, told apart by its shape as Bruno's importer tells them apart
      PostmanExport.cs      #     a Postman v2.0 or v2.1 export read as @usebruno/converters 0.26.0 reads it, with a
                            #     note for each script, example, auth, or setting the collection won't hold
      InsomniaExport.cs     #     an Insomnia v4 export read as insomnia-to-bruno.js reads it: the workspace as the
                            #     collection, environments merged over the base, and a note for each thing left out
      JsValues.cs           #     JavaScript's view of JSON: truthiness, String(), JSON.stringify, Number's toString
      ImportMediaTypes.cs   #     a file body's content type from its extension, as mime-types would, for common ones
      CollectionImport.cs   #     the files, named as Bruno's app names them (sanitizeName, "Name - 1", "Name (1)"),
                            #     written into a new folder only, taken back if a write fails or it's cancelled
      ImportYaml.cs         #     opencollection.yml, folder.yml, environments, and requests as filestore 0.15.0 writes them
      ImportBru.cs          #     bruno.json, collection.bru, folder.bru, environments, and requests as @usebruno/lang 0.42.0 does
  Inu.Cli/                  # `inu` (AssemblyName inu, PublishAot). References Core only.
    Program.cs              #   the only code that touches the real console, environment, and signals; fills a CliHost
    CliHost.cs              #   stdout/stderr/stdin, TTY and colour flags, environment, working and temporary
                            #   directories, resolver
    CliApp.cs               #   argv in, bytes out, exit code back: --version, --help, and routing to commands (decision 31)
    ExitCodes.cs, Text.cs   #   PLAN §4.3's exit codes; UTF-8, no BOM, \n output
    WindowsConsole.cs       #   a Windows console: ANSI colour on, and the code page UTF-8 while inu runs
                            #   (LibraryImport, so AllowUnsafeBlocks)
    Utf8ConsoleOutput.cs    #   switching the code page and putting it back exactly once (decisions 42, 74)
    Send/                   #   `inu send` (decisions 32-34), over Core's Curl/ parser and builder (decision 41):
      StdinRequest.cs       #     the current directory, the environment, and stdin for @-, read on a thread of its own
      OAuth2Step.cs         #     an OAuth 2.0 token before the request, for `inu run` and `inu send --oauth2-profile`:
                            #     the token cache, -v's trace of the token requests, exit 2 without one (133)
      SendCommand.cs        #     send through the engine, then the output rules and exit codes (shared with `inu run`); the help text
      Trace.cs              #     stderr for -i and -v (nothing by default, like curl)
      ResultJson.cs         #     --json-result, with sensitive header values redacted, and an auth's API key
                            #     (its header's value, or its value in the URL's query) left out (decision 131)
      JsonPrettyPrinter.cs  #     Core's JsonFormatter with jq's ANSI colours, for a terminal
    History/                #   `inu history` (decision 53), and how the commands open the store (CliHistory; a send's store honours the
                            #   keep-full-bodies setting, decision 97; `inu run` reads INU's stored variables, decision 127;
                            #   `inu send` its OAuth 2.0 profiles, decision 132)
    Open/                   #   `inu open` (decision 81): OpenCommand checks the entry and hands it over; GuiLaunch
                            #     builds each platform's launch command (decision 26) and runs it
    Save/                   #   `inu save` (decision 92): SaveCommand, arguments and output over Core's CollectionSaver
    Run/                    #   `inu run` (decision 123): --env and --env-var, send's output options, request options
                            #     refused; Core's CollectionRun, an OAuth 2.0 token when the auth needs one (OAuth2Step,
                            #     decision 133), then SendCommand's send, print, and save
  Inu.App/                  # INU desktop app (AssemblyName INU; Avalonia 12, Fluent theme, compiled bindings, PublishAot;
                            #   CommunityToolkit.Mvvm and AvaloniaEdit, decision 57). References Core only.
    Program.cs              #   startup; starts reading the settings before Avalonia, so the window is made in its theme (decision 119)
    StartupArguments.cs     #   `INU --open <id>`, which `inu open` starts it with
    FootprintProbe.cs       #   `INU --footprint`: ready/shown on stdout, send/quit on stdin, for the harness (decision 73)
    App.axaml               #   Fluent at its normal density, with the shiba accent; INU's styles (sidebar, editors, banners, the
                            #   status pill, methods) over the palette (decision 119) and the density's spacing
                            #   (decision 150); AvaloniaEdit's styles, the light
                            #   grid-cell templates (decision 62), and AvaloniaEdit's TextArea template without its
                            #   Document.Text watermark (decision 68)
    ShutdownAfterCleanup.cs #   quitting: asks the window first (unsaved collection edits, decision 129), then holds the
                            #   exit until the window's cleanup is done (decision 115)
    Themes/Palette.axaml    #   every colour INU sets itself, by role, in a Light and a Dark dictionary (decision 119)
    Themes/Comfortable.axaml #  INU's spacing in Comfortable density, in the application's resources (decision 150)
    Themes/Compact.axaml    #   CompactDensity: Fluent's compact resources copied, and INU's spacing in Compact, put in
                            #   a window's own resources by WindowDensity when it chooses Compact (decision 150)
    AppServices.cs          #   everything outside the window: engine and its temporary folder, clock, history directory,
                            #   settings, save dialog, the environment the proxy variables are read from (decision 98);
                            #   tests pass their own
    SaveFilePicker.cs       #   ISaveFilePicker and the platform's save dialog
    FolderPicker.cs         #   IFolderPicker and the platform's folder dialog, for opening a collection
    OpenFilePicker.cs       #   IOpenFilePicker and the platform's open dialog, for choosing an export to import (M13b)
    WebBrowser.cs           #   IWebBrowser and the system browser, for a link clicked in a schema's description (decision 147)
    ViewModels/             #   thin view-models over Core; slow work on the thread pool, results marshalled back
      MainWindowViewModel.cs  # tabs, opening history entries (from the sidebar, --open, or the inu open listener it
                              # starts), saving each send (the tabs' ISendHost); bringing a collection's tabs up to
                              # date when its files change outside INU, and reloading one on request (decision 96);
                              # a collection tab's Save, with the collection read again after it (decision 117); every
                              # collection request prepared with its chosen environment, INU's stored variables, and
                              # the process's environment, and the environment chosen for every tab of a collection (127);
                              # closing a tab and quitting, asking first about a collection tab's unsaved edits (129);
                              # the OAuth 2.0 token cache in the history database, shared with inu run (133)
      RequestTabViewModel.cs  # one request: rows, body, options; send and cancel; built from a history entry (decision 59);
                              # bodies too large to edit kept as bytes, pastes included (decision 68); the notice
                              # when a collection tab's file changes (decision 96); a collection request's OAuth 2.0
                              # token got off the UI thread before it's sent, cancellable with the send (decision 133)
      RequestTabViewModel.Collection.cs # a collection tab (decisions 105, 117): the request as its file holds it, its
                              # own headers as rows and the rest read-only, parameters in step with the URL, the body
                              # by type, unsaved edits, Save; sends prepared off the UI thread (decision 83); the
                              # collection's environment list, listed off the UI thread, and notes that follow it (127);
                              # whether closing it loses edits, and its Save's content, built off the UI thread (129)
      RequestTabViewModel.Auth.cs # a collection tab's Auth (decision 135): the mode, its fields, an API key's placement,
                              # what inherit gets; another mode starts empty, the file's own comes back as written
                              # the OAuth 2.0 token kept for its own or inherited auth, got anew or forgotten (136)
      RequestTabViewModel.GraphQL.cs # a GraphQL request's query (decision 137): the schema it checks with, by its URL
                              # as written and its environment, fetched on request through the request's own headers,
                              # auth, proxy, and -k, off the UI thread and cancellable; the query checked off the UI
                              # thread as typing pauses; completion at a caret, worked out off the UI thread; a
                              # plain tab's schema by its URL, asked with its headers as typed (decision 142); F1's
                              # place in the query, found off the UI thread, for the docs pane (decision 147)
      GraphQLDocsViewModel.cs # the schema documentation pane (decision 147): the place shown, Back and Forward, search
                              # as typed, each page or search built by Core off the UI thread, a web link to IWebBrowser
      RequestTabViewModel.BodyKind.cs # a plain tab's body as text or GraphQL (decision 142): New tab's GraphQL choice,
                              # switching that keeps both bodies (a GraphQL text body read into the editors off the UI
                              # thread, the editors written back as the body they send), the Content-Type row it adds
                              # and takes back, and the GraphQL body's Content-Length worked out as typing pauses; a
                              # history entry's GraphQL body opened in the editors, and the text body sent as written
                              # until they're edited (decision 146)
      HeaderRowViewModel.cs   # a header row; Host and Content-Length rows that follow the request
      ResponseViewModel.cs    # status, headers, timing; the body presented off the UI thread and loaded in slices;
                              # Pretty/Raw, Load full, Save to file (decisions 66, 68); owns the result or entry
                              # its body came from, disposed once nothing reads it (decision 69)
      AppendSlices.cs         # how much of the rest goes in per slice: about 8 ms on whatever machine (decision 90)
      HistoryViewModel.cs     # the sidebar: polls HistoryWatcher, lists the latest 1,000 (decision 60); marks a GraphQL
                              # entry GQL and calls it by its operation, each request body told once, by its hash,
                              # off the UI thread (decision 146)
      CollectionsViewModel.cs # open collections as a flat list of the rows in view, expanded by path; opening off the
                              # UI thread; reopened at start from settings (decisions 84, 85); checked every 2 s
                              # and on activation for changes outside INU, read again keeping unchanged rows (96)
      SaveToCollectionViewModel.cs # "Save to collection" (decision 94): a history entry into a folder of an open
                              # collection through Core's CollectionSaver; the entry read, compared with the tab's
                              # editor, and the file written off the UI thread; the new request revealed in the sidebar
      RequestFileViewModel.cs # New request (HTTP or GraphQL, decision 139), Rename, and Move in the collections sidebar
                              # (decision 95), through Core's CollectionEditor off the UI thread; the collection read
                              # again either way, the request revealed, and the window told, so a new request opens (a
                              # GraphQL one in its query editor) and open tabs follow a move
      MethodChoicesViewModel.cs # the method box (decision 149): the standard methods, the request's own method off the
                              # list as an item of its own, and Custom…'s field, which takes only an HTTP token
      PasteCurlViewModel.cs   # "Paste curl" (decision 138): a command typed, pasted, or offered from the clipboard, a
                              # large one kept out of the text box; read by Core's CurlPaste off the UI thread and
                              # opened in a tab (RequestTabViewModel.FromCurlAsync), or why not, the panel left open
      ImportCollectionViewModel.cs # "Import collection" (M13b, decision 153): the export, the folder, and the format;
                              # Core's CollectionImport off the UI thread, the new collection opened in the sidebar,
                              # and the report, set once into a virtualised list
      UnsavedEditsViewModel.cs # "Save your edits?" (decision 129): Save (Save all), Don't save, or Cancel, closing a
                              # collection tab with unsaved edits or quitting with any
      VariablesViewModel.cs   # the Variables panel (decision 127): INU's global variables, and the chosen environment's
                              # secrets (read off the UI thread) with the values typed in INU; nothing kept until Save
      OAuth2ProfilesViewModel.cs # the OAuth 2.0 profiles panel, from Settings (decision 132): each profile's fields,
                              # the secret as dots until asked; Save refuses what inu send couldn't use
      SettingsViewModel.cs    # the settings flyout over SettingsStore: the theme as three choices (decision 119), the
                              # proxy as three choices and an address (decisions 98, 110), and the message when an
                              # earlier settings.json moved in; the OAuth 2.0 profiles the panel saves (decision 132)
    Views/                  #   MainWindow (sidebar of History and Collections, a one-line tab strip that scrolls, one kept view per tab, and the
                            #   Save to collection, request file, Variables, OAuth 2.0 profiles, Paste curl, Import, and
                            #   unsaved-edits panels over it, SaveToCollectionView, RequestFileView, VariablesView,
                            #   OAuth2ProfilesView, PasteCurlView, ImportCollectionView, and UnsavedEditsView; the collections
                            #   list's menu and F2; a middle click closing a tab; closing the window asking first), RequestTabView (and its paste
                            #   handling), ResponseView, keyboard shortcuts in MainWindow's code-behind;
                            #   JsonColorizer, JSON colouring one line at a time (decision 68) in the palette's colours;
                            #   GraphQLEditor, the query editor's GraphQL colouring (per line), its problems dashed
                            #   underneath (the lines on screen), and completion in AvaloniaEdit's list (decision 137);
                            #   GraphQLDocsView, the docs pane beside the query, a virtualised list of
                            #   GraphQLDocsRowView rows, text runs hit-tested for links (decision 147);
                            #   ReferenceMarks, the references nothing sets marked in a collection tab's text boxes (a
                            #   layer behind the presenter's text), read-only rows, and editors (per line; decision 128);
                            #   MethodBox, the method list of a tab and of New request, with Custom… in a flyout
                            #   (decision 149);
                            #   Tint, a method's or status's colour from the palette, following the theme, and
                            #   ThemeVariantConverter, the setting as the window's variant (decision 119);
                            #   WindowDensity, the density setting on the window (decision 150); the
                            #   read-only inherited headers' converters (decision 117)
tests/
  Directory.Build.props     # xunit.v3 + VSTest runner for every *.Tests project
  Inu.Testing/              # shared fixtures, not a test project (decision 30): LoopbackServer (Kestrel,
                            #   raw-byte /echo and any path under it, HTTPS, [::1]), FakeTokenEndpoint (an OAuth 2.0
                            #   token endpoint on it) and ManualClock (decision 133), RawServer (scripted bytes), FakeHostResolver,
                            #   FullDiskFileSystem, CountingFileSystem (open temporary files), SpilledBody,
                            #   LoopbackProxy (a forward proxy: CONNECT, absolute form, 407s), ProxyEnvironmentCases
                            #   (proxy variables both front ends' tests send through, decision 98), HandoffPipes
                            #   (a fresh inu open endpoint per test, raw clients, stuck listeners); GraphQLFixtureServer
                            #   (a Hot Chocolate executor over a fixture schema, answering on it; decision 137),
                            #   LargeSchema, an introspection answer of 1,000 generated types (decision 147), and
                            #   GeneratedIntrospection (an introspection answer of any size, decision 148); CiBudgets and
                            #   Timings, where every test's timing is recorded instead of asserted (decision 93)
  Inu.HistoryProbe/         # a console app the concurrency tests run as separate writer, reader, and pruning processes,
                            # and as INUs loading (moving settings.json in) and saving settings (decision 109), and
                            # keeping GraphQL schemas (decision 148)
  Inu.ConsoleProbe/         # plays the user's shell on a Windows console: sets its code page, runs inu, reports it after
  Inu.Core.Tests/           # Core behaviour: the engine against Inu.Testing's servers; the history store
                            #   (round-trips, sensitive headers, retention, failures, filters, multi-process concurrency);
                            #   Bodies/: every awkward body CLAUDE.md lists, charsets, hex, the formatter and its limits;
                            #   Collections/: the YAML and .bru readers and writers, every fixtures/bruno collection,
                            #   prepared requests on /echo; Auth/: the OAuth 2.0 token flow against FakeTokenEndpoint
                            #   GraphQL/: the lexer and parser (against Hot Chocolate's), validation, completion and
                            #   the docs pane's F1 at fixed cursor positions, its pages, search, and Markdown,
                            #   introspection against GraphQLFixtureServer, and kept schemas (damaged rows, the
                            #   cap, reads raced by fetches and forgets);
                            #   Import/: fixtures/postman and fixtures/insomnia imported and compared with expected/
                            #   byte for byte, opened, and prepared; the report; names Bruno numbers; failures and
                            #   cancelling taken back; Insomnia's inline cases (variables, environments, cycles);
                            #   Curl/: pasted commands split as each shell would (bash itself checks the POSIX
                            #   cases), and every fixtures/curl command pasted building what its argv builds
  Inu.Cli.Tests/            # CliApp in-process (CliRun/Cli fake the host, history in a temp directory);
                            #   fixtures/curl golden cases; the built inu.dll as a process (stdin, pipes, SIGINT);
                            #   on Windows, the built inu on a real console through WindowsPseudoConsole (ConPTY):
                            #   code pages, colour, Ctrl+C, temporary files (WindowsConsoleTests, decision 74)
  Inu.App.Tests/            # Avalonia.Headless (Skia rendering, so frames can be captured) against Inu.Testing's
                            #   server and temporary history directories: sending, re-sending history entries on
                            #   /echo, the sidebar fed by Inu.HistoryProbe in another process, settings, keyboard;
                            #   DispatcherStallProbe and the stall tests, the Performance tests `make perf` runs
                            #   alone (decisions 62, 93); the response
                            #   pane over loopback (ResponsePaneTests), the request body editor (RequestBodyTests),
                            #   collections opened, browsed, and sent (CollectionTests), undefined variables marked
                            #   where they're written (UndefinedVariableTests), the GraphQL query editor (GraphQLTabTests),
                            #   GraphQL tabs without a collection (PlainGraphQLTabTests), GraphQL entries in
                            #   history (GraphQLHistoryTests), the schema documentation pane (GraphQLDocsPaneTests),
                            #   EditorThemeTests (decision 68's watermark), JsonColorizerTests, ThemeTests (light,
                            #   dark, and the system's; the palette's contrast; decision 119), DensityTests (Compact and
                            #   Comfortable; LayoutAudit, controls clipped, squeezed, or overlapping; decision 150),
                            #   VisualPolishTests (every view and panel in both themes and densities and at the
                            #   minimum size, its frames kept; RowAudit, a row's heights and its text centred) and
                            #   PolishTests (M36's fixes; decision 152)
  Inu.Architecture.Tests/   # the boundary rules below, read from compiled IL metadata (decision 24);
                            #   inu.dll and INU.dll are copied to modules/cli and modules/app (decision 30)
assets/
  mascot/                   # the shiba: originals in source/, and the PNGs build.py derives from them (decision 65);
                            #   referenced by no project, so not in any binary
artifacts/                  # git-ignored build output:
  publish/<rid>/            #   `make publish-aot`: cli/inu, app/INU
  package/<rid>/            #   `make package`: the install (INU/ and INU/bin/, or INU.app), and inu-<version>-<rid>.zip
                            #   (.tar.gz on Linux) beside it (decision 72)
  footprint/<rid>/          #   `make footprint`: footprint.json and footprint.md
  timings/                  #   CI's INU_TIMING_REPORT: one timings-<pid>.tsv per test process (decision 93)
bench/
  Inu.Bench/                # BenchmarkDotNet over Core's hot paths (`make bench`): history save and list, and the
                            #   response pane's body pipeline (BodyPresenterBenchmarks); baselines/ holds committed results
  Inu.Footprint/            # the footprint harness (`make footprint`, decision 73): the packaged binaries against
                            #   Inu.Testing's loopback server, timed and measured from outside; PLAN §4.9's budgets,
                            #   and a regression of more than 15% over the baseline, reported (decision 93)
  footprint/<rid>.json      # the committed baselines, one per platform CI builds (decision 73)
fixtures/
  curl/                     # argv per shell (bash, pwsh 7.3, Windows PowerShell 5.1, cmd) -> expected request; README.md
  bruno/                    # Bruno collections pinned to Bruno's Nov 2026 serializer, in YAML and in .bru (bru-*):
                            # Bruno's own shape, hand-edited, broken, a broken root, and the files INU writes (saved/,
                            # bru-saved/);
                            # checked out byte for byte; README.md
  postman/                  # Postman exports, and expected/, the collections Bruno's import makes of them in YAML and
                            # .bru, which INU's import is held to byte for byte (M13b); README.md
  insomnia/                 # Insomnia v4 exports, and expected/, the collections Bruno's import makes of them in YAML and
                            # .bru, which INU's import is held to byte for byte (M13c); README.md
```

## The rule

There are three layers, and only one of them has logic worth testing on its own.

- **`Inu.Core`** owns behaviour: what a request is, how it goes over the wire, what came back, how it's stored, how variables resolve, how collection files are read and written. It may use the BCL and AOT-clean libraries. It may not reference Avalonia or any UI assembly, write to `System.Console`, hold static mutable state, or touch the filesystem, the OS secret store, or the clock except through abstractions passed in (`TimeProvider`, a file-system interface, an `ISecretStore`). Expected failures come back as values.
- **`Inu.Cli`** owns the terminal: argv in, bytes out, exit code. It hands curl-style flags to Core's curl parser and builder (decision 41), calls the engine, and formats the result under the PLAN §4.3 output rules. Its entry point takes its stdout, stderr, TTY flags, environment, and history directory as parameters so tests can run it in-process. It may not reference Avalonia.
- **`Inu.App`** owns the window: views, view-models, dispatching. View-models call Core off the UI thread and marshal results back; they hold UI state, not behaviour.

The CLI and the GUI never call each other. They meet in the history store (SQLite WAL, polled via `PRAGMA data_version`), and in exactly one other place: the `inu open` named pipe, which carries a single well-formed "open this history id" message and rejects anything else.

This boundary is load-bearing because it is what makes the first two priorities checkable. Every byte the engine sends can be asserted against an echo server in the same process; history concurrency can be tested with plain processes and a temp directory; and nothing interesting needs a window, a real terminal, or the internet to reach from a test.

`Inu.Architecture.Tests` enforces it by reading the compiled assemblies' metadata (decision 24):

- Core references no UI assembly (Avalonia, SkiaSharp, HarfBuzzSharp, MicroCom, CommunityToolkit.Mvvm), no `System.Console`, and neither front end.
- Core has no static field that is neither `readonly` nor `const` (static auto-properties with setters included; compiler-generated lambda caches and state machines excluded).
- Core never reads `DateTime.Now`/`UtcNow`/`Today` or `DateTimeOffset.Now`/`UtcNow`; it takes a `TimeProvider`.
- Core and the CLI each reference only the shared framework plus an explicit allow-list of packages (`Microsoft.Data.Sqlite` for Core; `Inu.Core` for the CLI). Adding a package to either list is the visible half of a `docs/DECISIONS.md` entry.
- The CLI references no UI assembly, and the CLI and the GUI never reference each other.
- Core touches the filesystem (`File`, `Directory`, `FileInfo`, `DirectoryInfo`, `FileSystemInfo`, `FileStream`, `RandomAccess`) only inside `PhysicalFileSystem`, read from method-body IL so lambdas and async methods count (decision 50). SQLite opening its own database file is the one exception.
- Both front ends read curl's arguments with `Inu.Core.Curl` (the CLI's `SendArguments` and `RequestBuilder`, the window's `CurlPaste`), and neither defines a parser of its own (decisions 41, 138).
- Only `Inu.Core.Handoff` uses `System.IO.Pipes`; neither front end does, so the `inu open` pipe stays the one direct channel between them (decision 81). On macOS and Linux the pipe is a socket file in the data directory, which .NET creates and deletes itself; the listener makes the directory through `IFileSystem`.

## Testing

Run `make check`. The suite needs no credentials and no network, and that is a property to defend rather than a coincidence.

**What gates, and what reports (decision 93).** A test asserts behaviour: the send came back cancelled, `inu` exited 130, the row appeared. How long it took goes to `Timings.Check` with a budget from `CiBudgets`, which records it for the timing report and fails only past `Timings.NeverHappened` (it didn't really happen) or under `INU_GATE_TIMINGS=1`. Tests whose subject is time itself carry `[Trait("Category", "Performance")]`: `make check` leaves them out, and `make perf` runs them on their own with their bars gated. CI runs both, and fails only on `make check`, the AOT build, and packaging.

- **Engine (Core):** in-process Kestrel on loopback (`Inu.Testing.LoopbackServer`) with an endpoint per awkward case, and `LoopbackProxy` in front of it for proxied sends; `/echo` returns the raw request as received, so header case, order, duplicates, and bodies are asserted byte for byte. `RawServer` scripts the responses Kestrel won't send (mixed-case duplicate headers, bare LF, truncation, garbage) and records requests Kestrel would reject. Timeouts, cancellation (≤ 100 ms), trickling chunked responses, redirect loops, and TLS failures with a generated self-signed certificate. DNS goes through `FakeHostResolver`, so no query leaves the machine.
- **CLI:** the entry point run in-process with injected streams, a fake TTY, and a temp history directory; assertions on stdout bytes, stderr text, exit code, and the history row. Golden tests map `fixtures/curl` command lines to expected parsed requests, and every unsupported flag has a test proving it fails by name.
- **History store:** multi-process concurrency (two writers plus a reader as separate processes), retention caps, an unwritable or full directory, and requests (secret headers included, decision 51) reading back exactly as sent.
- **`inu open` handoff:** a real pipe per test (`HandoffPipes.UniqueEndpoint`, never the user's own): ids delivered and acknowledged, malformed and oversized messages dropped with the listener still answering, a silent client timed out, a stuck GUI reported, a second listener refused, a stale socket file replaced; the CLI in-process with the launch recorded, each platform's launch command built on every platform, and a stand-in script started for real on macOS and Linux; the GUI headless, with the entry opened in a selected tab and a minimised window restored.
- **Collections:** every collection in `fixtures/bruno` opens, in either format, with blocks INU doesn't understand kept as written and malformed files located by line and column (M8); prepared requests are sent to `/echo` and compared byte for byte, and every `.bru` request prepares exactly as its YAML twin (M15). Written files (M9): the writer against Bruno's own output and `fixtures/bruno/saved`, every string in an awkward corpus read back as itself, and `inu save` entries sent to `/echo` and compared byte for byte with the original send. Edited in place (decision 117): every Bruno-written fixture request edited in every field, saved, read back as edited, and saved back to its original, byte for byte; hand-edited fixtures keep their comments, flow style, line endings, and unknown blocks. The same holds for `.bru` (M23): every `.bru` fixture request renamed and back, and edited in every field and saved back, byte for byte where Bruno wrote it. Variables (M10, decision 123): scope order, nesting, loops, undefined, typed and secret values, `.env`, and environments with `extends`, in both formats; `inu run` sent to `/echo` byte for byte against what a collection tab prepares, and the tab sending the same.
- **GUI:** Avalonia.Headless tests drive view-models and key interactions and assert on state, not pixels. The stall tests run the slow paths (a trickling response, a full sidebar, a large history entry, a 2,000-request collection) under a dispatcher-stall probe and fail, in `make perf`, if the UI thread is blocked past the bar (decisions 62, 80, 93); a new slow path gets a stall test of its own.
- **GraphQL:** an in-process Hot Chocolate server with a fixture schema; completion asserted at fixed cursor positions.
- **Architecture:** assembly-reference and API-usage rules from the section above.
- **Performance:** BenchmarkDotNet for hot paths; the footprint harness (`bench/Inu.Footprint`) launches both packaged AOT binaries, measures size, cold send, cold start, and working set, and reports a regression of more than 15% (and more than a noise floor) over `bench/footprint/<rid>.json` (decision 73) as a warning, never a failure (decision 93).
- **Platforms:** CI's release jobs build, package, and measure Linux's binaries on every run, and run the whole suite on Windows and do the same for its binaries on every push to `master` and on a run started by hand (decisions 72, 93, 116). macOS has no CI job; it is built and tested on the maintainer's Mac (decisions 113, 116). Tests for console and file-system behaviour only Windows has skip elsewhere and run there.

## Errors

- Core's public surface returns expected failures as typed results (for example a send result that distinguishes DNS, connect, TLS, timeout, cancelled, and HTTP status), not exceptions. Exceptions mean a bug.
- The CLI maps those results to the PLAN §4.3 exit codes (0, 1, 2, 3, 130) and writes one plain sentence to stderr saying what failed and what to do next. Usage errors name the offending flag and the nearest supported one.
- The GUI shows the same failures in the response pane, worded the same way; it never shows a stack trace to the user.
- A failed history write is a warning, never a failed request: the response is still printed or shown.
- No error message, log line, or exception message contains a secret value (an `Authorization` header, a secret variable, a token).
