# To do

Work that is known and not yet done. Remove an item when its branch is merged.

## Later, if wanted (from docs/library-payloads-plan.md)

- A catalog rule that states a library method's payload directly (`"type": "Dapper.SqlMapper"`, ...), for a
  library whose code cannot be followed. Only with the owner's agreement.
- Flurl's URL stays dynamic: it is rendered back from Flurl's parsed `Url` object.

## Later, if wanted (folders of solutions)

- In a folder of solutions, every solution's projects are evaluated by the MSBuild that Ionide's `Init.init`
  loaded into the process for the first one; a later `Init.init` cannot swap it. A solution whose global.json pins
  another SDK may be evaluated with the wrong one (not seen yet: a net8.0-pinned solution followed by a net10.0 one
  loaded fine). Analyzing each solution in a floorplan process of its own would fix it, and make `--parallel` safe
  to load in parallel. Its builds already get their own SDK (`claude/stop-sdk-environment-leaking`).

## Left to the owner

- Publishing the dotnet tool to NuGet.
- Choosing a license.
