# Quotation Factory BySoft Integration Agent

The repository is intended for Quotation Factory customers. This source code is made available to customers who wish to utilize this integration. No maintenance is performed on this source code. If additional support is required, you can contact us for assistance.

In this integration we handle manufacturabilitycheck request from Quotation Factory.

## Settings

These settings are in the `BySoftIntegrationSettings` section of `appsettings.json`.

| Setting | Default | Meaning |
|---|---|---|
| `BySoftApiTimeoutSeconds` | `300` | Seconds that one BySoft call may take, from 1 to 86400 |
| `MessageLanguage` | `En` | Language of the messages in Quotation Factory: `En` or `Nl` |

`QF.BySoft.Integration.exe --check-settings` loads and logs the settings, then stops. The exit code is 0 when they are valid and 1 when they are not.

## Behavior

- An error from `SetBendingTechnology`, `SetCuttingTechnology` or `CheckPart` makes the part not manufacturable. Warnings are shown and do not refuse the part, except `CheckPart` warnings listed in `WarningsAsErrors`.
- Ids in the mapping workbooks must match the whole cell. Upper and lower case are equal.
- Each request imports into its own folder in BySoft. An existing part is updated, replaced or deleted only if `UserInfo3` holds the project and part type of the request.
- A new part is removed again if BySoft refuses to update it. If that also fails, the log names the part to remove.
- Replies wait in `.staging`, beside `Input` and `Output`, until the agent has read the previous reply for the same part.
