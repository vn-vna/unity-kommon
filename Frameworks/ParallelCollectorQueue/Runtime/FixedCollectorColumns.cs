using System;
using System.Collections.Generic;

namespace Com.Scheherazade.Common.Frameworks.ParallelCollectorQueue
{
    /// <summary>Cold validation of exact column order. Group collapse must leave an acyclic removal graph.</summary>
    public static class FixedCollectorColumns
    {
        public static void Validate(IReadOnlyList<CollectorDefinition> definitions, IReadOnlyList<int> columns, int queueCount)
        {
            if (definitions == null || columns == null || columns.Count != definitions.Count || queueCount < 1)
                throw new ArgumentException("Fixed columns must name one valid queue per collector.");
            var nodes = new int[definitions.Count];
            var firstByGroup = new Dictionary<int, int>();
            var ids = new HashSet<int>();
            var groupColumns = new Dictionary<int, HashSet<int>>();
            for (int index = 0; index < nodes.Length; index++)
            {
                CollectorDefinition definition = definitions[index];
                if (columns[index] < 0 || columns[index] >= queueCount || definition.RequiredUnits < 1
                    || definition.Id < 0 || definition.TypeId < 0 || definition.LinkedGroupId < -1 || !ids.Add(definition.Id))
                    throw new ArgumentException("Invalid fixed-column collector definition or column.");
                nodes[index] = index;
                int group = definition.LinkedGroupId;
                if (group < 0) continue;
                if (!firstByGroup.TryGetValue(group, out int first))
                {
                    firstByGroup.Add(group, index);
                    groupColumns.Add(group, new HashSet<int> { columns[index] });
                    continue;
                }
                if (!groupColumns[group].Add(columns[index])) throw new ArgumentException("Linked collectors must occupy different authored columns.");
                nodes[index] = first;
            }
            foreach (var members in groupColumns.Values)
                if (members.Count < 2) throw new ArgumentException("Linked groups must contain at least two collectors.");
            var edges = new List<int>[nodes.Length];
            var indegree = new int[nodes.Length];
            var previous = new int[queueCount];
            Array.Fill(previous, -1);
            for (int index = 0; index < nodes.Length; index++)
            {
                int node = nodes[index], column = columns[index], from = previous[column];
                if (from >= 0)
                {
                    (edges[from] ??= new List<int>()).Add(node);
                    indegree[node]++;
                }
                previous[column] = node;
            }
            var ready = new Queue<int>();
            int total = 0, visited = 0;
            for (int index = 0; index < nodes.Length; index++)
            {
                if (nodes[index] != index) continue;
                total++;
                if (indegree[index] == 0) ready.Enqueue(index);
            }
            while (ready.Count > 0)
            {
                int node = ready.Dequeue();
                visited++;
                if (edges[node] == null) continue;
                foreach (int next in edges[node]) if (--indegree[next] == 0) ready.Enqueue(next);
            }
            if (visited != total) throw new ArgumentException("Linked collectors create a column-order hold cycle; change the links, not the authored queue order.");
        }
    }
}
