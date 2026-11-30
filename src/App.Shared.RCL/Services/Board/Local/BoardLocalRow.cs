using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Board.Local;

/// <summary>
///     Plain board row for local-first stores. The stored fields live on
///     <see cref="BoardItemFields" />, and the local-only fields are declared here.
/// </summary>
public class BoardLocalRow : BoardItemFields
{
    public string UserKey { get; set; } = "";

    public bool AwaitingServerCreate { get; set; }

    public static BoardLocalRow FromModel(string userKey, BoardItem item, bool awaitingCreate)
    {
        var row = new BoardLocalRow
        {
            UserKey = userKey,
            AwaitingServerCreate = awaitingCreate
        };
        row.CopyFrom(item);
        return row;
    }

    public override BoardLocalRow Clone()
    {
        var copy = new BoardLocalRow
        {
            UserKey = UserKey,
            AwaitingServerCreate = AwaitingServerCreate
        };
        copy.CopyFrom(this);
        return copy;
    }
}
