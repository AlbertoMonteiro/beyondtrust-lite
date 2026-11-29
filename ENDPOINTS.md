# Contract of BeyondTrust Lite

Base path: `/BeyondTrust/api/public/v3`. A call outside this list answers **501** and logs a warning.

Every call only carries `Authorization: Bearer`; there is no session cookie. JSON is PascalCase and errors are a JSON
string. *Requires* is what the simulator demands from the caller (UAM = User Accounts Management, SS = Secrets Safe).
Besides the errors listed, every call except the token one answers 401 without a valid token, and calls with a body
answer 400 for malformed JSON and 415 for another media type.

The details follow the current API reference (docs.beyondtrust.com/bips/reference); where it is silent, the 25.1 guide.

## Safes

| Method and route | Success | Requires | Errors |
|---|---|---|---|
| `GET /secrets-safe/safes` | 200, every safe the caller can read, without paging | SS Read | 403 |
| `POST /secrets-safe/safes` | 201, the creator gets every flag | SS Full | 400, 403, 409 |
| `GET /secrets-safe/safes/{safeId}` | 200 | SS Read + flag Read | 403, 404 |
| `DELETE /secrets-safe/safes/{safeId}` | 204, deletes the content | SS Full + flag Manage | 403, 404 |
| `GET /secrets-safe/safes/{safeId}/safe-permissions` | 200 | SS Read + flag Read | 403, 404 |
| `PUT /secrets-safe/safes/{safeId}/safe-permissions` | 204 | SS Read + flag Manage | 400, 403, 404 |

Safe names are unique across the whole vault, so a name used by a safe the caller cannot read is also 409.

## Users and groups

| Method and route | Success | Requires | Errors |
|---|---|---|---|
| `POST /users` | 201 | UAM Full | 400, 403, 409 |
| `GET /users/{userId}` | 200, `ClientSecret` always null | UAM Read | 403, 404 |
| `DELETE /users/{userId}` | 200, invalidates tokens and grants | UAM Full | 403, 404 |
| `POST /users/{userId}/RecycleClientSecret` | 201, the body is a JSON string | UAM Full | 403, 404 |
| `GET /users/{userId}/usergroups` | 200 | UAM Read | 403, 404 |
| `POST /users/{userId}/usergroups/{groupId}` | 201 with the group | UAM Full | 403, 404 |
| `POST /usergroups` | 201 | UAM Full (and administrator, if it comes with SS) | 400, 403, 409 |
| `GET /usergroups/{groupId}` | 200 | UAM Read | 403, 404 |
| `DELETE /usergroups/{groupId}` | 200 | UAM Full (and administrator, if it has SS) | 400, 403, 404 |
| `GET /usergroups/{groupId}/permissions` | 200 | UAM Read | 403, 404 |
| `POST /usergroups/{groupId}/permissions` | 204 | UAM Full | 400, 403, 404 |

## Authentication, folders and secrets

| Method and route | Success | Requires | Errors |
|---|---|---|---|
| `POST /auth/connect/token` (form) | 200 | valid credential and an active group | 400, 401 |
| `POST /auth/signappin` | 200 | Bearer | 403 |
| `POST /auth/signout` | 200 | Bearer | |
| `GET /secrets-safe/folders` | 200 | SS Read | 403 |
| `POST /secrets-safe/folders` | 201 (`ParentId` may be the safe id) | SS Read + flag Create | 400, 403, 404 |
| `POST /secrets-safe/folders/{id}/secrets` (credential) | 201 | SS Read + flag Create | 400, 403, 404, 409 |
| `POST /secrets-safe/folders/{id}/secrets/text` | 201 | SS Read + flag Create | 400, 403, 404, 409 |
| `GET /secrets-safe/secrets?Path&Title&Separator&Limit&Offset&Decrypt` | 200 | SS Read + flag Read | 400, 403 |
| `GET /secrets-safe/secrets/{id}` | 200, with `Password` if it is a credential | SS Read + flag Read | 403, 404 |
| `GET /secrets-safe/secrets/{id}/text` | 200, with `Text` | SS Read + flag Read | 403, 404 |

A query filter that is not simulated answers 501 instead of being ignored.

## To be confirmed against a real tenant

| Point | What the simulator does |
|---|---|
| `PermissionID` and `AccessLevelID` | Synthetic values of `seed.json`. **They must match the ones your application uses**, otherwise it is 400 |
| `RecycleClientSecret` | 201 (current reference); the 25.1 guide says 200 |
| Body of `POST /users` | Has `ClientID` and `ClientSecret` (25.1); the current schema lists neither |
| `AccessPolicyID` | Required and greater than zero; the value is not validated |
| `POST .../permissions` | Only changes the permissions sent, without removing the others |
| User without a group | 401 already on the token |
| Recycled secret | Tokens already issued stay valid until they expire |
| `PermissionFlags` | Accepts `["Read","Create"]` and `["Read, Create"]`; only the combinations of the 25.1 guide |
| Deleting a safe | Requires the Manage flag, besides the feature |
| Unknown principal on `PUT safe-permissions` | 404 |
| Duplicate secret title in a folder | 409 (25.1 guide) |
| Duplicate folder | 400 (current reference); the 25.1 guide says 409 |
| Body of the errors | JSON string |
