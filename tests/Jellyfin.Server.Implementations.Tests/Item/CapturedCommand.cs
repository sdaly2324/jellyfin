using System.Collections.Generic;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// One SQL command EF Core sent, with its parameters (recorded by <see cref="SqlCommandCapture"/>).
/// </summary>
/// <param name="Text">The SQL.</param>
/// <param name="Parameters">The parameters' names and values.</param>
internal sealed record CapturedCommand(string Text, IReadOnlyList<(string Name, object? Value)> Parameters);
