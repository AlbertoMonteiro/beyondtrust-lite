using BeyondTrust.Lite.State;

namespace BeyondTrust.Lite.Endpoints;

public static class UsersEndpoints
{
    public static void MapUsers(this IEndpointRouteBuilder api)
    {
        var users = api.MapGroup("").WithTags("Users");
        users.MapPost("/users", (CreateUserRequest body, Caller caller, LiteStore store) => store.CreateUser(caller, body).ToCreated())
            .Describe<UserResponse>("Creates an application user", 201, 400, 403, 409, 501)
            .WithBodyExample("""{ "UserType": "Application", "UserName": "my-app", "AccessPolicyID": 1 }""");
        users.MapGet("/users/{userId:int}", (int userId, Caller caller, LiteStore store) => store.GetUser(caller, userId).ToOk())
            .Describe<UserResponse>("Gets a user", 200, 403, 404);
        users.MapDelete("/users/{userId:int}", (int userId, Caller caller, LiteStore store) => store.DeleteUser(caller, userId).ToEmptyOk())
            .Describe("Deletes a user, its tokens and its grants", 200, 403, 404);
        users.MapPost("/users/{userId:int}/RecycleClientSecret",
            (int userId, Caller caller, LiteStore store) => store.RecycleClientSecret(caller, userId).ToCreated())
            .Describe<string>("Replaces the client secret and returns the new one", 201, 403, 404);
        users.MapGet("/users/{userId:int}/usergroups",
            (int userId, Caller caller, LiteStore store) => store.GetUserGroups(caller, userId).ToOk())
            .Describe<IReadOnlyList<GroupResponse>>("Lists the groups of a user", 200, 403, 404);
        users.MapPost("/users/{userId:int}/usergroups/{groupId:int}",
            (int userId, int groupId, Caller caller, LiteStore store) => store.AddUserToGroup(caller, userId, groupId).ToCreated())
            .Describe<GroupResponse>("Adds a user to a group", 201, 403, 404);

        var groups = api.MapGroup("").WithTags("Groups");
        groups.MapPost("/usergroups", (CreateGroupRequest body, Caller caller, LiteStore store) => store.CreateGroup(caller, body).ToCreated())
            .Describe<GroupResponse>("Creates a group", 201, 400, 403, 409, 501)
            .WithBodyExample("""{ "GroupName": "my-group", "GroupType": "BeyondInsight", "Permissions": [{ "PermissionID": 2, "AccessLevelID": 1 }] }""");
        groups.MapGet("/usergroups/{groupId:int}", (int groupId, Caller caller, LiteStore store) => store.GetGroup(caller, groupId).ToOk())
            .Describe<GroupResponse>("Gets a group", 200, 403, 404);
        groups.MapDelete("/usergroups/{groupId:int}", (int groupId, Caller caller, LiteStore store) => store.DeleteGroup(caller, groupId).ToEmptyOk())
            .Describe("Deletes a group", 200, 400, 403, 404);
        groups.MapGet("/usergroups/{groupId:int}/permissions",
            (int groupId, Caller caller, LiteStore store) => store.GetGroupPermissions(caller, groupId).ToOk())
            .Describe<IReadOnlyList<PermissionGrant>>("Lists the permissions of a group", 200, 403, 404);
        groups.MapPost("/usergroups/{groupId:int}/permissions",
            (int groupId, PermissionGrant[] body, Caller caller, LiteStore store) =>
                store.SetGroupPermissions(caller, groupId, body).ToNoContent())
            .Describe("Sets the given permissions and keeps the others", 204, 400, 403, 404)
            .WithBodyExample("""[{ "PermissionID": 2, "AccessLevelID": 1 }]""");
    }
}
