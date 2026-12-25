namespace MemBooster.Services;

/// <summary>Turns one list into another with the fewest row changes, so rows that didn't move are never rebuilt.</summary>
public static class ListDiff
{
    public static void Apply<T>(IList<T> current, IReadOnlyList<T> desired) where T : class
    {
        var wanted = new HashSet<T>(desired, ReferenceEqualityComparer.Instance);
        for (var i = current.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(current[i]))
            {
                current.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < current.Count && ReferenceEquals(current[i], desired[i]))
            {
                continue;
            }

            // Already further down (its rank changed)? Take it out first, or it would end
            // up in the list twice.
            for (var j = i + 1; j < current.Count; j++)
            {
                if (ReferenceEquals(current[j], desired[i]))
                {
                    current.RemoveAt(j);
                    break;
                }
            }

            current.Insert(i, desired[i]);
        }

        while (current.Count > desired.Count)
        {
            current.RemoveAt(current.Count - 1);
        }
    }
}
