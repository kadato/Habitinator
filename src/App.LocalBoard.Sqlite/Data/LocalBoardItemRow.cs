using App.Shared.RCL.Services.Board.Local;

using Microsoft.EntityFrameworkCore;

namespace App.LocalBoard.Sqlite.Data;

[Index(nameof(UserKey), nameof(Section))]
public sealed class LocalBoardItemRow : BoardLocalRow
{
    public static LocalBoardItemRow From(BoardLocalRow source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var row = new LocalBoardItemRow
        {
            UserKey = source.UserKey,
            AwaitingServerCreate = source.AwaitingServerCreate
        };
        row.CopyFrom(source);
        return row;
    }
}
