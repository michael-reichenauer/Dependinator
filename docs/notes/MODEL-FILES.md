# Sharing a diagram through the repo

A model is two things in one saved document today: what the parser and the layout make of the
code, and what people decided (rules, an arrangement, colors, labels). The plan is to keep the
second part as two small text files in the repo, `.dependinator/<model>.rules` and
`.dependinator/<model>.layout`, so that teammates get a diagram with the code, branches each
have their own, and a rule is a one-line diff in a pull request. The first part stays a local
cache that a parse makes again.

The design with its trade-offs is https://claude.ai/artifact/Xz9ESSxw857qJ5jq4UY4xA (Dec 15
2026). Michael's decisions (Dec 15 and 16) are listed at its end; the ones that shape the code:

- The files are committed and shared by the team, in `.dependinator/` at the repo root, and are
  created by a deliberate "Share this diagram in the repo" (the app indicates and asks once).
  A user can keep a diagram personal (a setting per repo): then the same two texts live in the
  local database.
- Rules and accepted cycles are a file of their own, apart from the layout.
- Any move in a container stores that whole container, one line per container.
- Hidden and dimmed nodes are shared. The view (zoom, offset) and unfolded cards are not.
- A node move may show as a changed file at once.
- In the cloud the later edit wins (no conflict dialog), VS Code writes edits from the browser
  into the files, and on another branch it asks first. The browser app can edit rules too.
- No backward compatibility is needed.

## Phase 1 (built, Dec 16 2026): the texts

`src/Dependinator.UI/Modeling/Sharing/`. Nothing in the app uses it yet: a model is saved and
synced as before.

- `ModelFiles.Of(modelDto, previous, keepMissing)` gives the two texts of a model, and
  `files.ApplyTo(modelDto)` gives a model the user's part of the texts in place of its own. Both
  work on the saved form (`ModelDto`), like `SourceLayout`, so they need no live model.
- `LineFile` is the format: one JSON object per line, a header line first, lines sorted by kind
  and name, names written as they are (`List<T>`). A reader skips what is no JSON object
  (conflict markers, half a line) and takes the last line for a subject, so a `merge=union`
  merge cannot break a file. A value of the wrong type is "not set", never an error. Lines of a
  kind the version does not know are kept and written back, and so are unknown properties on a
  line it knows (`KnownProperties`): an older version must not remove what a teammate's newer
  one wrote. A new property therefore goes into `KnownProperties` with the code that reads it.
- `RulesFile`: `rule`, `allow`, `cycle`, `dismissed` lines, rule kinds by the names the AI and
  the MCP tools use (`ArchitectureRule.KindNames`). Nothing is dropped for missing nodes: the
  model keeps such a rule and shows it as unresolved.
- `LayoutFile`: `option`, `source`, `in` (a container the user arranged, with the places of all
  its children), `node` (alias, colors, icon, visibility, and a drawn node's own data), `line`
  (bends and label, by its two ends) and `link` (a drawn link). Examples are at the top of each
  class and pinned in `ModelFilesTests`.

What to know before building on it:

- **A line is named by its ends, but a saved `LineDto` has only the hashed id** (and the names
  only with a label). `LineDto.Ends` carries them from `Model.SerializeToDto` in memory only
  (`[JsonIgnore]`, so the content hash of a saved model is unchanged). A `ModelDto` read from
  storage has no ends: its routed lines without a label are written only when the old text
  names them (the id is matched). Make the texts from a live model's DTO.
- **`keepMissing` decides about lines for code that is gone.** With it, what the old text says
  about nodes the model does not have is kept (an alias, a container, a child's place in a
  container, a line with a missing end). Without it they are dropped. The design: drop only when
  the file is written for an edit of the user's after a parse without errors. A parse that is
  still running (a fresh clone fills the model in batches) looks like missing code too: phase 2
  must never write with `keepMissing: false` then.
- **What `ApplyTo` does with places.** A container in the text is arranged as the text says. A
  child the text does not place keeps its place when the model had the container arranged
  already, else it loses it and the container is flagged for a layout (which places only the
  new children of an arranged container). A container the text does not have is the layout's
  again. What a node inherits from a hidden ancestor is worked out again from the text.
  A line drawn in a container that the text arranges anew loses its automatic bends (they were
  made for the old places) and is straight until it is routed again; with a DTO read from
  storage no ends are known, so then every automatic bend goes when any container is arranged
  anew. Phase 2 should route those lines (`LineRoutes`) once the model is loaded.
- Member rows are not in a container's line: their card places them (`MemberCard`), by how it
  is folded on each device.
- Places are written as whole numbers, a container's zoom with 6 decimals and its offset with
  one, so a model is not byte-identical after a round trip. It is stable from then on.
- Not in the texts: a container the user only panned or zoomed inside (that does not set
  `IsChildrenLayoutCustomized`), and a node's automatic color. Whether teammates should see the
  same automatic colors is open.
- Measured on the demo (12,865 nodes, server): 29 ms to write, 54 ms to apply. The browser app
  is about 10 times slower.

Known and left for phase 2 (found in review, they need changes to the app itself):

- **A bent line in a container nobody arranged.** The bends are shared, the places of the nodes
  are not (bending a line does not set `IsChildrenLayoutCustomized`), so a teammate whose layout
  differs (another density setting or layout version) gets the bends beside other places. Mark
  the container arranged when a line in it is bent, or write its places with the line.
- **Two branches that each draw a note** get the same generated name ("Note 1",
  `DiagramPlacement.UniqueShortName`), and after a merge the last line wins: one note is lost
  without a word. Drawn nodes need names that cannot collide (a short random part) before the
  files are shared.

## Next

2. **Files in the repo.** "Share this diagram in the repo", the indicator and the one-time
   question, writing through the language server and the web host (atomic), a file watcher
   (apply after a drag ends, and after the parse a branch switch triggers), `.gitattributes`
   with `merge=union`, the personal mode's setting and the question when the team's files
   arrive beside a personal diagram. Check how GitHub's merge button treats `merge=union`.
   A workspace model's files are `workspace.rules` and `workspace.layout`, and it reads the
   layout files of its sources' own models for a source it has no layout for (if that stays
   simple).
3. **Cloud sync in three parts** (parsed snapshot, rules, layout, with the branch): VS Code
   sends all and takes rules and layout, the browser takes all and sends rules and layout,
   later edit wins per line. The API changes, and `HasUserEdits` and the structure hash go or
   shrink.
4. **Follow-ups.** A rename guess, the branch and commit shown in the browser app, a command
   that lists and clears lines for missing code.
