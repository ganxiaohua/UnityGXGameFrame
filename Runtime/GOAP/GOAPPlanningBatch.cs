using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Profiling;

namespace GameFrame.Runtime
{
    internal enum GOAPResult { None, Stale, Ready }

    // Owned by one world's GOAPCapability. Only the main thread touches agents or these collections.
    internal sealed class GOAPPlanningBatch : IDisposable
    {
        private sealed class Search
        {
            internal EffEntity Owner;
            internal GOAPAgent Agent;
            internal int Revision;
            internal IGOAPGoal Goal;
            internal GOAPState Desired;
            internal readonly List<GOAPActionBase> Actions = new();
            internal GOAPSearchWorkspace Workspace;
            internal bool NeedsJob;

            internal bool Matches(GOAPAgent agent, IGOAPGoal goal, List<GOAPActionBase> actions)
            {
                if (!ReferenceEquals(Agent, agent) || Revision != agent.Revision ||
                    !ReferenceEquals(Goal, goal) || !Desired.SameState(goal.DesiredState)) return false;
                if (!NeedsJob) return true;

                // The action fields are public, so list membership and an agent revision alone are insufficient.
                ref var job = ref Workspace.Job;
                if (!job.WorldState.SameState(agent.WorldState) || actions.Count != job.ActionCount) return false;
                for (int i = 0; i < actions.Count; i++)
                {
                    var action = actions[i];
                    if (!ReferenceEquals(Actions[i], action) || !job.Cost[i].Equals(action.Cost) ||
                        !job.Preconditions[i].SameState(action.Preconditions) ||
                        !job.Effects[i].SameState(action.Effects)) return false;
                }
                return true;
            }
        }

        private static readonly ProfilerMarker WaitMarker = new("GOAP.CompletePrevious");
        private static readonly ProfilerMarker ScheduleMarker = new("GOAP.Schedule");
        private readonly Stack<Search> free = new();
        private readonly Dictionary<EffEntity, Search> pending = new();
        private readonly List<Search> requests = new();
        private NativeList<JobHandle> handles;
        private int worldVersion;
        private bool inStep;

        internal bool HasPending => pending.Count != 0;

        internal void BeginStep(int version)
        {
            if (inStep) throw new InvalidOperationException("Cannot re-enter GOAP planning during a fixed step.");
            CompleteJobs();
            if (worldVersion != version) ReleaseUnclaimed();
            worldVersion = version;
            inStep = true;
        }

        private void CompleteJobs()
        {
            if (!handles.IsCreated || handles.Length == 0) return;
            using var sample = WaitMarker.Auto();
            JobHandle.CompleteAll(handles.AsArray());
            handles.Clear();
        }

        // Called from TickActive, so the entity is alive and its generation still matches the dictionary key.
        internal GOAPResult TryTake(EffEntity owner, GOAPAgent agent, IGOAPGoal goal,
            List<GOAPActionBase> actions, List<GOAPActionBase> result)
        {
            if (!pending.Remove(owner, out var search)) return GOAPResult.None;
            try
            {
                if (!search.Matches(agent, goal, actions)) return GOAPResult.Stale;
                result.Clear();
                if (search.NeedsJob) search.Workspace.CopyPath(actions, result);
                return GOAPResult.Ready;
            }
            finally
            {
                Recycle(search);
            }
        }

        internal void Request(EffEntity owner, GOAPAgent agent, IGOAPGoal goal, List<GOAPActionBase> actions)
        {
            var desired = goal.DesiredState;
            var world = agent.WorldState;
            int limit = world.Satisfies(desired) ? 0 : GOAPPlan.CheckedNodeLimit();
            if (!free.TryPop(out var search)) search = new Search();
            search.Owner = owner;
            search.Agent = agent;
            search.Revision = agent.Revision;
            search.Goal = goal;
            search.Desired = desired;
            search.NeedsJob = false;
            requests.Add(search);
            // Even an empty plan is delivered on the next fixed step, with no worker work.
            if (limit == 0 || actions.Count == 0) return;
            search.Actions.AddRange(actions);
            search.Workspace.Prepare(world, desired, actions, limit, Allocator.Persistent);
            search.NeedsJob = true;
        }

        internal void EndStep()
        {
            inStep = false;
            ReleaseUnclaimed();
            if (requests.Count == 0) return;
            using var sample = ScheduleMarker.Auto();
            foreach (var search in requests)
                pending.Add(search.Owner, search);
            requests.Clear();

            if (!handles.IsCreated) handles = new NativeList<JobHandle>(pending.Count, Allocator.Persistent);
            if (handles.Capacity < pending.Count) handles.Capacity = pending.Count;
            foreach (var search in pending.Values)
            {
                if (!search.NeedsJob) continue;
                handles.AddNoResize(search.Workspace.Job.Schedule());
            }
            if (handles.Length != 0) JobHandle.ScheduleBatchedJobs();
        }

        private void Recycle(Search search)
        {
            search.Agent = null;
            search.Goal = null;
            search.Actions.Clear();
            free.Push(search);
        }

        private void ReleaseUnclaimed()
        {
            // Owners removed or destroyed since submission have no TickActive to consume their results.
            foreach (var search in pending.Values) Recycle(search);
            pending.Clear();
        }

        public void Dispose()
        {
            CompleteJobs();
            if (handles.IsCreated) handles.Dispose();
            ReleaseUnclaimed();
            foreach (var search in requests) Recycle(search);
            requests.Clear();
            while (free.TryPop(out var search)) search.Workspace.Dispose();
        }
    }
}
