using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;

namespace GameFrame.Runtime
{
    public class GOAPPlan : IDisposable, IVersions
    {
        public static int MaxSearchNodes = 64;
        public int Versions { get; private set; }
        private Action onfinishAction;

        // Standalone callers keep their synchronous contract. ECC owns its own persistent workspaces.
        public void Plan(GOAPState worldState, IGOAPGoal goal, List<GOAPActionBase> availableActions,
            List<GOAPActionBase> result)
        {
            int version = ++Versions;
            result.Clear();
            var desired = goal.DesiredState;
            if (!worldState.Satisfies(desired))
            {
                int maxNodes = CheckedNodeLimit();
                if (availableActions.Count != 0)
                {
                    var workspace = new GOAPSearchWorkspace();
                    try
                    {
                        workspace.Prepare(worldState, desired, availableActions, maxNodes, Allocator.TempJob);
                        workspace.Job.Run();
                        if (version == Versions) workspace.CopyPath(availableActions, result);
                    }
                    finally
                    {
                        workspace.Dispose();
                    }
                }
            }
            if (version == Versions) NotifyFinished();
        }

        internal static int CheckedNodeLimit() => MaxSearchNodes > 0 ? MaxSearchNodes :
            throw new InvalidOperationException($"{nameof(MaxSearchNodes)} must be greater than zero.");

        public void SetFinishedAction(Action finishAction) => onfinishAction = finishAction;
        internal void NotifyFinished() => onfinishAction?.Invoke();

        public void Dispose()
        {
            onfinishAction = null;
            Versions++;
        }
    }

    // One exclusive set of native buffers per in-flight search. Only the job struct goes to workers.
    internal struct GOAPSearchWorkspace : IDisposable
    {
        internal SearchAlgorithms Job;

        internal void Prepare(GOAPState world, GOAPState goal, List<GOAPActionBase> actions,
            int maxNodes, Allocator allocator)
        {
            int count = actions.Count;
            if (!Job.Status.IsCreated || Job.Cost.Length < count || Job.OpenList.Capacity < maxNodes)
            {
                int capacity = Math.Max(count, Job.Cost.Length);
                int nodes = Job.OpenList.IsCreated ? Math.Max(maxNodes, Job.OpenList.Capacity) : maxNodes;
                Dispose();
                Job.Preconditions = new NativeArray<GOAPState>(capacity, allocator, NativeArrayOptions.UninitializedMemory);
                Job.Effects = new NativeArray<GOAPState>(capacity, allocator, NativeArrayOptions.UninitializedMemory);
                Job.Cost = new NativeArray<float>(capacity, allocator, NativeArrayOptions.UninitializedMemory);
                Job.OpenList = new NativeList<GOAPPlanNode>(nodes, allocator);
                Job.CloseList = new NativeHashSet<int>(nodes, allocator);
                Job.ActionPathIndex = new NativeList<int>(nodes, allocator);
                Job.Status = new NativeReference<GOAPSearchStatus>(allocator);
            }

            Job.WorldState = world;
            Job.GoalState = goal;
            Job.MaxNodeCount = maxNodes;
            Job.ActionCount = count;
            for (int i = 0; i < count; i++)
            {
                var action = actions[i];
                Job.Preconditions[i] = action.Preconditions;
                Job.Effects[i] = action.Effects;
                Job.Cost[i] = action.Cost;
            }
        }

        internal void CopyPath(List<GOAPActionBase> actions, List<GOAPActionBase> result)
        {
            var status = Job.Status.Value;
            if (status != GOAPSearchStatus.Success)
            {
                SearchAlgorithms.Report(status, Job.MaxNodeCount);
                return;
            }
            foreach (int index in Job.ActionPathIndex)
                result.Add(actions[index]);
        }

        public void Dispose()
        {
            if (Job.Preconditions.IsCreated) Job.Preconditions.Dispose();
            if (Job.Effects.IsCreated) Job.Effects.Dispose();
            if (Job.Cost.IsCreated) Job.Cost.Dispose();
            if (Job.OpenList.IsCreated) Job.OpenList.Dispose();
            if (Job.CloseList.IsCreated) Job.CloseList.Dispose();
            if (Job.ActionPathIndex.IsCreated) Job.ActionPathIndex.Dispose();
            if (Job.Status.IsCreated) Job.Status.Dispose();
            Job = default;
        }
    }
}
