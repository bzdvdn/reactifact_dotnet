# ADR 0004: Extract the HTML dashboard into `Reactifact.AspNetCore.Dashboard`

- **Status:** accepted
- **Date:** 2026-12-25
- **Context:** `Reactifact.AspNetCore` contained both the runtime HTTP API
  (`/run`, `/stream`, chat, online eval) and the optional HTML dashboard
  (`UiTraceService`, `UiTraceEndpointMapper`, `UiTraceColumns`,
  `UiTraceProjection`, `ContractsPageHtml`, `HtmlTemplates` + ~300 KB of
  embedded templates). `MapReactifact` mapped the dashboard pages implicitly,
  so every API host shipped the UI and its endpoints. The UI is a distinct
  attack surface and needs to evolve independently from the API package.

## Decision

1. Create the optional package `Reactifact.AspNetCore.Dashboard` (same
   `Reactifact.AspNetCore` namespace for source compatibility) containing the
   dashboard services, embedded templates and page mappers:
   `MapReactifactTracePages`, `MapReactifactContractsPage` and the new
   one-call `MapReactifactDashboard`.
2. `Reactifact.AspNetCore` keeps the API-only surface: `MapReactifact` maps
   `POST /run` and `POST /stream`; `ReactifactApiOptions` keeps API/ownership/
   security options and becomes non-sealed.
3. `ReactifactDashboardOptions : ReactifactApiOptions` owns dashboard options
   (`DashboardId`, `TemplateDirectory`, `TraceColumns`, `AllowUnownedTraces`,
   titles and `MapTracePages`/`MapContractsPage` toggles).
4. The Dashboard project references `Reactifact.AspNetCore` (never the
   reverse). `Reactifact.AspNetCore` grants `InternalsVisibleTo` to the
   Dashboard assembly for shared security conventions and the internal API
   mapping core (`MapReactifactCore`), which returns the mapped group, effective
   application, trace store and normalized prefix so pages use the same
   prefix/store/authorization as the API.
5. Web examples and tests that show the dashboard switch to
   `MapReactifactDashboard`; API-only hosts keep `MapReactifact`. The public
   API snapshot for `Reactifact.AspNetCore` is updated and a snapshot for
   `Reactifact.AspNetCore.Dashboard` is added.

## Consequences

- **Positive:** API-only hosts do not reference or ship dashboard code,
  templates or UI endpoints; the UI can evolve, be reviewed for XSS/surface
  separately and later be swapped for a static/Razor frontend; dependency
  direction is explicit and enforced by project references.
- **Breaking change before 1.0:** `MapReactifact` no longer maps `/traces`,
  `/sessions`, `/hitl`, `/contracts` or `/ui`; callers must reference
  `Reactifact.AspNetCore.Dashboard` and use `MapReactifactDashboard` (or map
  pages explicitly). Dashboard-only properties moved from
  `ReactifactApiOptions` to `ReactifactDashboardOptions`.
- **Cost:** one more package to version/release and one extra project
  reference for hosts that want the HTML UI.
