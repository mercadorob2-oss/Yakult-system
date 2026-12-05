# Asset Request Feature - Design

| Field | Value |
|---|---|
| Date | 2026-12-04, flow revised 2026-12-05 |
| Status | Built and tested against the prototype database. Migrations are run by the database owner. |
| Branch | `Russel-work` (consider a new branch for asset work after committing current changes) |
| Hard rule | The cartridge process is not changed. Asset work is added beside it. |

---

## 1. Goal

Extend the Request Portal so it handles asset requests as well as cartridge requests.

| Request type | Meaning |
|---|---|
| New Item | A general request, for example "a computer". No specific model is required. |
| Replacement | Replaces a specific existing asset. Includes an IT assessment of that asset. |

---

## 2. Who does what

| Part | Portal | Notes |
|---|---|---|
| New Item form | Yakult Systems Portal | Requester enters category, description, optional model, quantity, justification. |
| Replacement form | Yakult Systems Portal | Requester picks the asset being replaced, adds justification. |
| Requester status view ("My requests") | Yakult Systems Portal | Five-stage tracker. |
| Optional print preview | Request Portal | Collapsible panel beside the queue: the printed copy with empty signature slots, live signature while signing. |
| Demo data | Both portals | "View demo data" shows samples in every stage; nothing is saved. Developers only in the Request Portal. |
| Supervisor queue | Request Portal | Requester's department approvers, like the cartridge queue. |
| IT queue (assessment and item decision) | Request Portal | IT Supervisors. |
| Manager queue | Request Portal | Department Manager, or an IT Manager for any request. |
| Comptroller queue | Request Portal | Company wide. |
| History and CSV export | Request Portal | Same pattern as cartridge `History`. |
| Asset Requests navigation entry | Request Portal | Only edit to existing files: `PortalHub\Index.cshtml`, `_MasterNav.cshtml`. |

### Connection between the portals

Shared database. The Systems Portal inserts rows into `dbo.AssetRequest` and `dbo.AssetRequestItem`. The Request Portal reads and updates the same tables. No API.

Verification status: the Request Portal `appsettings.json` and the Systems Portal `appsettings.Local.json` both point at `Yakult_Inventory_System_DEV` on `192.168.100.186,50301`. The Systems Portal base `appsettings.json` has an empty connection string and relies on the Local file or an environment variable. Confirm the deployed Systems Portal uses the same database before go-live.

---

## 3. Approval flow

Revised 2026-12-05. It follows the cartridge flow (the requester's department approves first) with extra steps, and every step is signed with an e-signature (draw or upload).

```
Requester submits (Systems Portal, "Request Forms")
        |
   PendingSupervisor   Department Supervisor of the requester          signature, step 1
        |
   PendingIT           IT Supervisor: assessment (Replacement) and     signature, step 2
        |              final item decision (both types)
   PendingManager      Manager of the requester's department, or       signature, step 3
        |              any Manager in the IT department
   PendingComptroller  Comptroller (Sir Kawasaki) or delegate          signature, step 4
        |
   Approved
```

`Rejected` can end the request at any pending step, with a reason. `Cancelled` is the requester withdrawing it, allowed until IT has signed.

| Rule | Decision |
|---|---|
| Replacement assets | A replacement is always for assets in the register (picked from the search). There is no free-text asset, replacement or model box. IT decides what replaces each asset. |
| Items per request | One request can hold up to 10 items (New) or 10 assets (Replacement), one row each on the form, with one shared reason. Each asset of a replacement is assessed on its own by IT (condition, recommendation, findings). The same asset cannot appear twice, and an asset that already has an open request cannot be added to another. No migration is needed: `dbo.AssetRequestItem` and `dbo.AssetRequestAssessment` already work per row. |
| A step without a signature | Does not pass. The button is blocked in the browser and refused by the server. |
| Supervisor step (1) | Anyone with an active approver title (Coordinator, Supervisor or Manager in `dbo.ApprovalRoleTitle`) in the requester's company, branch and department, except the requester. Same rule as the cartridge approval queue. |
| Supervisor step skipped | When the requester holds an approver title, or nobody else in the requester's department can approve. The request then starts at `PendingIT`. The skipped step has no row in the trail. |
| IT step (2) | IT department staff who hold a Supervisor title. Any of them can sign. IT staff without that title cannot. |
| Manager step (3) | Either the Manager of the requester's department, or a Manager in the IT department (any request). One signature is enough. |
| Manager step skipped | When the requester is a Manager. |
| Comptroller step (4) | Named in `dbo.AssetApprover`. A delegate row (`IsDelegate = 1`, optional `ValidFrom` and `ValidTo`) covers absence. |
| Nobody acts on their own request | Applies at every step. |
| Cost thresholds | None. Every request goes to the Comptroller. |
| Rejection | Ends the request. The requester starts a new one. |
| Who is told | The next step's approvers get a bell notification when a request reaches them. IT is told only after the Supervisor has signed. The requester is told at each stage and at the end. |
| IT email | The email to the IT support address is sent only for requests that reach IT directly. Otherwise IT gets the Request Portal bell when the Supervisor signs. |

Trail rows in `dbo.AssetRequestApproval`: `StepOrder` 1 Supervisor, 2 IT, 3 Manager, 4 Comptroller. A skipped step has no row.

Migration for this flow: `Migration_AssetRequest_AddSupervisorStep.sql` (adds the `PendingSupervisor` status and the `Supervisor` and `IT` roles to the two check constraints). Both portals check for it at run time. Until it has run, a request that must wait for a Supervisor is refused with a clear message, and the IT review is blocked with a warning instead of failing.

---
## 4. Requested vs Decided item

The requester's input is a suggestion. IT decides the final item before the Manager and Comptroller approve, so approvers see a concrete item.

| Columns on `AssetRequestItem` | Filled by | When |
|---|---|---|
| `RequestedCategoryId`, `RequestedDescription`, `RequestedModel`, `RequestedQuantity` | Requester | On submit |
| `ReplacesItemId` | Requester | On submit (Replacement only) |
| `DecidedItemId`, `DecidedDescription`, `DecidedModel`, `DecidedQuantity`, `DecidedAmount`, `DecidedByUserId`, `DecidedAt` | IT | During `PendingIT` |

IT may change quantity or add lines. Changes are recorded through the Decided columns, and the Requested values are never overwritten. The requester can see the decided item in the status view.

---

## 5. Database

Scripts are in `DATABASES\Yakult-DB-Production\dbo\Scripts\`. You run them yourself. Run in this order, on `Yakult_Inventory_System_DEV` first.

| Order | Script | Creates |
|---|---|---|
| 1 | `Migration_AssetRequest_CreateTables.sql` | `AssetRequest`, `AssetRequestItem`, `AssetRequestAssessment`, `AssetRequestApproval` |
| 2 | `Migration_AssetApprover_CreateTable.sql` | `AssetApprover` and a guarded seed for Sir Kawasaki |

Both scripts are idempotent, create new tables only, and do not alter any cartridge table.

| Table | Purpose |
|---|---|
| `AssetRequest` | One row per request. Type (`New` or `Replacement`), requester, company, branch, department, status, justification. `RequestNumber` is `AR-00001` style. |
| `AssetRequestItem` | Request lines with Requested and Decided columns. |
| `AssetRequestAssessment` | IT assessment: condition, findings, recommendation (`REPLACE`, `REPAIR`, `RETAIN`). |
| `AssetRequestApproval` | One row per step. `StepOrder` 1 = Supervisor, 2 = IT, 3 = Manager, 4 = Comptroller (a skipped step has no row). Records decision, actor, remarks, time, and who a delegate acted for. |
| `AssetApprover` | Comptroller and delegate. |

Status values: `PendingIT`, `PendingManager`, `PendingComptroller`, `Approved`, `Rejected`, `Cancelled`.

### Why separate tables

| Reason | Detail |
|---|---|
| `CartridgeApproval` | Its `CK_CartridgeApproval_ApprovalRole` only allows Manager, Supervisor and Coordinator. `Comptroller` cannot be stored without changing it. |
| `CartridgeAuthorization` | One approval per employee, one step. The asset flow needs several steps per request. |
| `ApprovalRoleTitle` | Read by the cartridge flow. Adding a row could change cartridge behavior. Not modified. |
| `dbo.[User]` | Has an encrypted guard trigger that silently drops new columns, so no columns are added to it. |

### Existing data used (read only)

| Table | Use |
|---|---|
| `dbo.Employee`, `dbo.Department`, `dbo.Branch`, `dbo.Company` | Requester and scoping. |
| `dbo.Item` | Existing asset (`ReplacesItemId`), decided item (`DecidedItemId`). Has `SerialNumber`, `ModelNumber`, `CategoryId`, `ConditionID`. |
| `dbo.Asset` | Optional serial and model lookup. |
| `dbo.ItemCategory`, `dbo.Condition` | Form lists. |
| `dbo.ApprovalRoleTitle` | Identifies Managers. |

---

## 6. Request Portal work (management and approval)

New files only, modeled on the cartridge authorization path.

| Piece | Modeled on |
|---|---|
| `AssetRequestController` with `[RequireLogin]` | `AuthorizationController` |
| IT, Manager and Comptroller queue views and detail panel | `SupervisorQueue.cshtml`, `Details.cshtml`, `_DetailsPanel.cshtml` |
| History view and CSV export | `Authorization\History.cshtml`, `ExportHistoryCsv` |
| `AssetRequestWebRepository` | `CartridgeAuthorizationWebRepository` (new queries, not shared) |
| View models | `AuthorizationViewModels.cs` |
| Notifications | `CartridgeEmailService`, `NotificationService` (extended with asset templates, not changed for cartridges) |
| Pending queue per role | New queries. Do not reuse `GetPendingForApproverAsync`, which depends on cartridge position rules. |

The Request Portal is an SDK-style project, so new files need no csproj registration.

---

## 7. Systems Portal work (forms)

| Piece | Detail |
|---|---|
| New Item form | Category, description, optional model, quantity, justification. Inserts `AssetRequest` (`PendingIT`) and `AssetRequestItem`. |
| Replacement form | Pick the asset being replaced (search by serial or model, requester's own assets first), justification. |
| Status view | Requester's own requests with the current step, assessment result and decided item. |
| Authentication | Existing Systems Portal sign-in. Windows (AD) sign-in uses `dbo.UserAdAccountLink`. Employees without an AD link can be added manually in Account Management later. |

To confirm in the Systems Portal code before building: whether it writes to the database directly or through a repository layer, and its existing form conventions.

---

## 8. Desktop Account Management (later)

A page to manage `AssetApprover` rows (Comptroller and delegate). Any new desktop `.cs` file must be added to the app csproj with a `<Compile Include>` entry. Not needed for the first release if the seed script works.

---

## 9. Build order

| Step | Work | Touches existing files |
|---|---|---|
| 0 | Commit current work in three groups: approver AD column, IT assignee fix, stopgap SQL | n/a |
| 1 | You run both migration scripts on DEV | No |
| 2 | Request Portal: repository, controller, queues, detail, history | Nav and hub only |
| 3 | Request Portal: notifications for asset steps | No |
| 4 | Systems Portal: New Item form, Replacement form, status view | Home navigation only |
| 5 | Testing: both flows end to end, cartridge regression run | n/a |
| 6 | Rollout: production migrations, deploy both portals | n/a |

---

## 10. Open items and risks

| Item | Current assumption |
|---|---|
| Where does the requester's status view live? | Systems Portal. |
| Requester is a Manager: skip the Manager step? | Yes, go straight to the Comptroller. |
| How an employee holds an asset (which table links employee to item) | No dedicated table exists. The picker ranks assets by `dbo.Set.ReceivedById` (held by the requester) then `dbo.Set.CurrentDepartmentId` (requester's department) through `dbo.SetItem`, and falls back to a plain search of the asset register. Only one set has `ReceivedById` filled in DEV today, so in practice most results are ranked "Other assets". Employees can type a description when the asset is not found. |
| Single Comptroller | Delegate row required for absences. |
| Unlinked approvers | Not a blocker. Add manually in Account Management later. |
| Sir Kawasaki seed | Inserts only if exactly one active employee matches `%Kawasaki%`. Check the script output. |
| Signatures | Required, same as cartridge. See section 11. |
| Cartridge regression | Run the cartridge flow end to end after each Request Portal change. |
| Environment | `Yakult_Inventory_System_DEV` is the intended working database, per AGENTS.md. Do not infer the environment from the suffix. |


---

## 11. Signatures (same as cartridge)

The asset flow follows the cartridge process: the approver signs to approve. Every step is signed: the department Supervisor, the IT Supervisor, the Manager and the Comptroller.

| Rule | Detail |
|---|---|
| Who signs | Supervisor (step 1), IT (step 2), Manager (step 3) and Comptroller (step 4). The IT signature sits above the save button of the IT review, and the request does not move on without it. |
| Input | Draw on a signature pad or upload a file, as in the cartridge `Details` page. |
| Required to approve | Yes. The server rejects an approval with no signature. The database also enforces it (`CK_AssetRequestApproval_SigRequired`). |
| Reject | No signature required. A reason is recorded. |
| Storage | On `AssetRequestApproval`: `SignatureData`, `SignatureSource` (`draw` or `upload`), `SignatureFileName`. Same layout as `dbo.CartridgeAuthorization`. |
| Signer context | `SignerPosition`, `SignerCompany`, `SignerBranch` are taken from the signed-in session, never from posted form values. This matches `AuthorizationController.Approve`. |
| Double signing | The approve call must update only a row that is still `Pending`, and report failure otherwise, as the cartridge flow does ("already signed"). |
| Delegate | When a delegate signs for the Comptroller, `ActedForEmpId` records the Comptroller. |
| Printing and preview | The printed copy (`AssetRequest/Print`, approved requests only) shows every signature. The optional preview panel beside the queue shows the same sheet before approval, with empty signature slots and a PREVIEW watermark. A signature being drawn or uploaded appears on the sheet right away, before anything is saved. |

---

## 12. Implementation status (2026-12-05)

Built and tested against the prototype database `YIMS_PROD`. The real database `Yakult_Inventory_System_DEV` was only read. Nothing is committed.

### Request Portal (processing)

| Piece | File |
|---|---|
| Controller | `Controllers\AssetRequestController.cs` (Index, Queue, Details, DetailsPanel, PendingStatus, SaveItDecision, Approve, Reject, Preview, Print, History, ExportHistoryCsv, SetDemoMode) |
| Repository | `Repositories\AssetRequestWebRepository.cs` |
| Role resolution (session cached 10 minutes) | `Services\AssetAccessService.cs` |
| Notifications | `Services\AssetNotificationService.cs` (`ASSET_PENDING_IT`, `ASSET_PENDING_MANAGER`, `ASSET_PENDING_COMPTROLLER`, `ASSET_APPROVED`, `ASSET_REJECTED`). `ASSET_PENDING_SUPERVISOR` is written by the Systems Portal at submission. |
| Demo data | `Services\AssetDemoService.cs` (developers only, negative ids, never saved) |
| Views | `Views\AssetRequest\` Index, Queue (split pane like the cartridge queue), Details, History, Preview, Print, `_AssetDetailsPanel`, `_AssetRequestSummary`, `_AssetSignaturePad`, `_AssetPrintSheet`, `_AssetDemoBanner` |
| Styles | `wwwroot\css\asset-queue.css`, `wwwroot\css\asset-print.css` |
| Sidebar link and hub card | `ViewComponents\AssetRequestNavViewComponent.cs`, `Views\Shared\Components\AssetRequestNav\` |

Existing files edited (all additive, cartridge behavior unchanged): `Program.cs` (DI), `Views\Shared\_MasterNav.cshtml`, `Views\PortalHub\Index.cshtml`, `Controllers\NotificationController.cs` (`ASSET_` notifications open the asset request).

### Systems Portal (Request Forms)

| Piece | File |
|---|---|
| Controllers | `Controllers\RequestFormsController.cs` (landing), `Controllers\AssetRequestController.cs` (NewItem, Replacement, Form, SearchAssets, Details, Cancel) |
| Repository | `Repositories\AssetRequestRepository.cs` (routing: Supervisor first or straight to IT) |
| Requester | `Services\RequesterResolver.cs` (employee, or an AD account that picks company, department and branch) |
| Email to IT | `Services\RequestFormsNotificationService.cs`, only for requests that reach IT directly |
| Demo data | `Models\RequestFormsDemoData.cs` |
| Views and assets | `Views\RequestForms\Index.cshtml`, `Views\AssetRequest\`, `wwwroot\css\request-forms.css`, `wwwroot\js\request-forms.js` |

### Who can do what

| Role | How it is decided | Sees |
|---|---|---|
| Supervisor (step 1) | Position matches any active title in `dbo.ApprovalRoleTitle` (Coordinator, Supervisor, Manager) | `PendingSupervisor` requests from the same company, branch and department, not their own |
| IT Supervisor (step 2) | IT department and a Supervisor title (developer accounts also) | All requests at `PendingIT` |
| Manager (step 3) | A Manager title. A department Manager sees their own department. An IT Manager sees every request. | `PendingManager` requests in scope |
| Comptroller (step 4) | Active row in `dbo.AssetApprover` (inside its optional date window). A delegate signs for the primary Comptroller and `ActedForEmpId` records this. | All requests at `PendingComptroller` |
| IT staff, Comptroller, developers | | Every request in History |
| Anyone | Requester or a previous approver | Their own requests in History and Details |

Safeguards: nobody can act on their own request. A second signature on a step is refused. A step needs a signature, in the browser, on the server, and in the database. The signer's position and company come from the session, never from posted values.

### Things to know before go-live

| Item | Detail |
|---|---|
| Run the migrations | `Migration_AssetRequest_CreateTables.sql` (if the signature columns are missing), `Migration_AssetApprover_CreateTable.sql`, `Migration_AssetRequest_AddSupervisorStep.sql`, and `Migration_AssetRequest_AllowAdRequester.sql` for requests from network accounts. Each portal tells the user clearly when a migration is missing. |
| Windows (AD) sign-in | The Request Portal login page has "Sign in with Windows". It uses the account the user is signed in to the computer with and finds the portal user through `dbo.UserAdAccountLink` (filled by Account Management, "Resolve and link"), the same link the Systems Portal uses. Nothing is created automatically, shared department accounts cannot use it, and an unlinked or inactive account gets a clear message. Off by default: set `WindowsAuthentication:Enabled` and `AllowedDomains` in `appsettings.Local.json`, and enable Windows Authentication next to Anonymous on the IIS site. The username and password form keeps working. |
| Comptroller needs a login | Yoichi Kawasaki (EmpId 1407) is in `dbo.AssetApprover` but has no `dbo.[User]` row, so he cannot sign in yet. |
| Dummy Comptroller | `dummy.comptroller` (EmpId 1931) and its `AssetApprover` row are for testing. Remove them before production. |
| Supervisor step | An approver counts only if they have an active account. If nobody in the requester's department does, the request goes straight to IT. |
| Manager step | A department with no Manager who can log in no longer leaves the request waiting: an IT Manager can sign any request. |
| Requester is a Manager | The Manager step is skipped. |
| Comptroller is the requester | Nobody else can approve unless a delegate row exists. |
| Request numbers | The identity counter jumped past 1000 after a SQL restart, so numbers look like `AR-01023`. Cosmetic only. |
| Desktop app | `Account Management > Asset Approvers` edits the Comptroller rows. It has been built but not opened in the app. |

---

## 13. Asset Management (after the Comptroller signs)

Added 2026-12-05. When the Comptroller signs, the request stays `Approved` and appears in **Asset Management** in the Request Portal, next to Asset Requests. IT receives the units (IN), issues them (OUT), and for a replacement takes the old asset back.

| Piece | Detail |
|---|---|
| Who | IT department staff and developers (not only IT Supervisors). Off unless `AssetManagement:Enabled` is true (set it in `appsettings.Local.json` once the migration has run). |
| Where | Portal Hub card and sidebar link **Asset Management**: To Receive, To Issue, To Retrieve, History. A request page (`AssetManagement/Fulfill/{id}`) holds the receive, issue and return forms. |
| Stages | `ToReceive`, `PartiallyReceived`, `ToIssue`, `ToRetrieve`, `Completed`. Read from `dbo.vw_AssetFulfillment`, which both portals use. No column was added to `dbo.AssetRequest`. |
| Migration | `Migration_AssetFulfillment_CreateTables.sql`: `dbo.AssetFulfillmentUnit` (one row per received unit: its Item, Set, Request and the receiver's signature), `dbo.AssetFulfillmentReturn` (one row per replaced asset taken back) and the view. Both portals check for it and say so when it is missing. |
| Notifications | IT staff get a bell (`ASSET_FULFILL_READY`) when the Comptroller signs. The requester gets one (`ASSET_ISSUED`) when units are issued. |
| Requester | The Request Forms status page of an approved request shows a **Delivery** card: arrived, handed over, serial numbers, and whether the old asset is back. |

### What each action writes

It writes the real inventory the way the desktop does. These were checked against the desktop code and against rows the desktop's Bulk Deploy wrote in the real database (only the QR image columns differ: the desktop fills them later when the set's QR code is printed).

| Action | Rows written, in one transaction |
|---|---|
| Receive a unit (IN) | `dbo.Item` (Hardware, 1 pcs, stock 1, brand new, `AffectsInventory`), a baseline `dbo.Inventory` row (Positive, 1), a `dbo.Renewals` base row, audit `Item Created` (IN), and the `AssetFulfillmentUnit` row. A unit IT already registered in the desktop can be linked by serial number instead (no new item). A category is required because `dbo.Item.CategoryId` cannot be empty. |
| Issue units (OUT) | One `dbo.Request` per unit (Completed, Negative, issued 1), one dispatched `dbo.[Set]` (Hardware, with company, branch, department and receiver), a `dbo.SetItem` per unit, a Negative `dbo.Inventory` row per unit, audit `Request Created` (OUT) per unit and one `Set Dispatched` (OUT). To the requester, or to the department and branch. The receiver's name and e-signature are required. |
| Take back the old asset | Keep: audit `Asset Returned` (IN). Dispose or Sell: the desktop's lifecycle decision (`ItemInspectionLog`, `ItemLifecycleDecision` Executed, Negative `dbo.Inventory`, the item archived and inactive, audit `Item Disposed` or `Item Sold`). |

Safeguards: nothing is partly saved; an unsigned or unnamed issue is refused; a unit cannot be received for more than the quantity IT decided, nor issued twice; the same serial number cannot be used twice; an old asset cannot be taken back twice.