using System;
using System.Collections.Generic;

namespace GameFrame.Runtime
{
    public class GOAPAgent : IDisposable
    {
        private IGOAPGoal currentGoal;

        private int currentActionIndex;

        private List<IGOAPGoal> goals;
        private Dictionary<Type, IGOAPGoal> goalsDict;

        private List<GOAPActionBase> actions;
        private Dictionary<Type, GOAPActionBase> actionsDict;

        private List<GOAPActionBase> resultActions;
        private List<GOAPActionBase> nextPlan;
        private GOAPActionBase runningAction;

        private GOAPPlan planner;
        private int lifetime;
        private bool updating;
        internal int Revision { get; private set; }
        private ulong binding;

        // A component owns one agent. Neither recycling its storage slot nor reusing the same
        // managed object may make an old copy of the component refer to a new owner.
        public readonly struct Handle : IDisposable
        {
            private static ulong nextBinding;
            private readonly ulong id;
            private readonly int index;

            public Handle(GOAPAgent agent)
            {
                if (agent.binding != 0)
                    throw new InvalidOperationException("A GOAP agent can only belong to one component.");
                agent.Init();
                index = ObjectDatas<GOAPAgent>.Instance.AddData(agent);
                id = agent.binding = checked(++nextBinding);
            }

            public GOAPAgent GetData()
            {
                if (id == 0) return null;
                var agent = ObjectDatas<GOAPAgent>.Instance.GetData(index);
                return agent != null && agent.binding == id ? agent : null;
            }

            public void Dispose()
            {
                var agent = GetData();
                if (agent == null) return;
                ObjectDatas<GOAPAgent>.Instance.RemoveData(index);
                // ReferencePool enqueues before calling Dispose. Finish callbacks before making
                // the agent available for reuse by an entity spawned from an exit callback.
                agent.Dispose();
                ReferencePool.Release(agent);
            }
        }

        public GOAPState WorldState { get; private set; } = GOAPState.Empty;

        public float ReplanInterval { get; set; } = 1.0f;

        private bool environmentalChanges;
        private bool goalsChanged;

        private float replanTimer;

        public void Init()
        {
            if (goals != null) return;
            Revision++;
            goals = ListPool<IGOAPGoal>.Get(8);
            goalsDict = DictPool<Type, IGOAPGoal>.Get(8);
            actions = ListPool<GOAPActionBase>.Get(16);
            actionsDict = DictPool<Type, GOAPActionBase>.Get(16);
            resultActions = ListPool<GOAPActionBase>.Get(8);
            nextPlan = ListPool<GOAPActionBase>.Get(8);
            // The caller may still change ReplanInterval after acquiring an ECC agent.
            replanTimer = float.PositiveInfinity;
            planner = ReferencePool.Acquire<GOAPPlan>();
        }

        public void SetFinishedAction(Action action)
        {
            planner.SetFinishedAction(action);
        }

        private void Invalidate(bool immediate = false)
        {
            Revision++;
            environmentalChanges = true;
            if (immediate) replanTimer = float.PositiveInfinity;
        }

        public void AddGoal<T>() where T : class, IGOAPGoal
        {
            var type = typeof(T);
            if (goalsDict.ContainsKey(type))
                return;
            var goal = ReferencePool.Acquire<T>();
            goals.Add(goal);
            goalsDict[type] = goal;
            goalsChanged = true;
            Invalidate();
        }


        public void RemoveGoal<T>() where T : class, IGOAPGoal
        {
            var type = typeof(T);
            if (!goalsDict.TryGetValue(type, out var goal))
                return;
            goals.RemoveSwapBack(goal);
            goalsDict.Remove(type);
            goalsChanged = true;
            bool active = ReferenceEquals(goal, currentGoal);
            Invalidate(active);
            if (active) StopGoal();
            ReferencePool.Release(goal);
        }

        public void AddAction<T>() where T : GOAPActionBase
        {
            var type = typeof(T);
            if (actionsDict.ContainsKey(type))
                return;
            var action = ReferencePool.Acquire<T>();
            actions.Add(action);
            actionsDict[type] = action;
            action.Agent = this;
            Invalidate();
        }

        public void RemoveAction<T>() where T : GOAPActionBase
        {
            var type = typeof(T);
            if (!actionsDict.TryGetValue(type, out var action))
                return;
            actions.RemoveSwapBack(action);
            actionsDict.Remove(type);
            bool running = action == runningAction;
            bool planned = resultActions.Contains(action);
            Invalidate(running || planned);
            if (planned) ClearPath();
            if (running) ExitAction();
            action.Agent = null;
            ReferencePool.Release(action);
        }

        public void SetWorldState(GOAPState state)
        {
            if (WorldState.SameState(state)) return;
            WorldState = state;
            Invalidate();
        }

        public void SetWorldState(int index, bool value)
        {
            var state = WorldState;
            state.Set(index, value);
            SetWorldState(state);
        }

        private void ClearPath()
        {
            resultActions.Clear();
            currentActionIndex = 0;
        }

        private void ExitAction()
        {
            var action = runningAction;
            if (action == null) return;
            runningAction = null;
            action.SetRunning(false);
            action.OnExit();
        }

        private void StopGoal()
        {
            int lease = lifetime;
            ClearPath();
            ExitAction();
            if (lease != lifetime) return;
            var goal = currentGoal;
            currentGoal = null;
            goal?.OnDeactivate();
        }

        private bool SelectGoal(int lease)
        {
            goalsChanged = false;
            int revision = Revision;
            for (int i = 0; i < goals.Count; i++)
            {
                goals[i].UpdatePriority();
                if (revision != Revision) return false;
            }

            IGOAPGoal best = null;
            float bestPriority = float.MinValue;
            for (int i = 0; i < goals.Count; i++)
            {
                var goal = goals[i];
                bool valid = goal.IsValid();
                if (revision != Revision) return false;
                if (!valid) continue;
                float priority = goal.Priority;
                if (priority > bestPriority)
                {
                    bestPriority = priority;
                    best = goal;
                }
            }

            if (ReferenceEquals(currentGoal, best)) return best != null;
            Revision++;
            StopGoal();
            if (lease != lifetime || best == null || !goals.Contains(best)) return false;
            currentGoal = best;
            best.OnActivate();
            return lease == lifetime && ReferenceEquals(currentGoal, best);
        }

        // 保留仍在运行的相同首动作。新计划为空时也要终止旧动作。
        private bool ApplyPlan()
        {
            int revision = Revision;
            if (nextPlan.Count == 0 || nextPlan[0] != runningAction)
                ExitAction();
            if (revision != Revision) return false;
            ClearPath();
            (resultActions, nextPlan) = (nextPlan, resultActions);
            return true;
        }

        private bool PlanStillCurrent(int lease, int revision)
        {
            if (lease != lifetime) return false;
            if (revision == Revision) return true;
            // A completion or exit callback changed our inputs. No old action may start next step.
            ClearPath();
            Invalidate(true);
            return false;
        }

        private bool PlanNow(int lease)
        {
            int revision = ++Revision;
            ClearPath();
            planner.Plan(WorldState, currentGoal, actions, resultActions);
            if (!PlanStillCurrent(lease, revision)) return false;
            if (resultActions.Count == 0 || resultActions[0] != runningAction)
                ExitAction();
            return PlanStillCurrent(lease, revision);
        }

        // 返回 true 表示前置条件失败，本步只重规划，不尝试执行替代动作。
        private bool ExecutePlan(float deltaTime, int lease)
        {
            var action = runningAction;
            if (action == null)
            {
                if (currentActionIndex >= resultActions.Count) return false;
                action = resultActions[currentActionIndex];
            }

            int revision = Revision;
            bool valid = action.CheckProceduralPrecondition();
            if (revision != Revision) return false;
            if (!valid)
            {
                ClearPath();
                ExitAction();
                return true;
            }

            if (runningAction == null)
            {
                runningAction = action;
                action.OnEnter();
                if (lease != lifetime || runningAction != action) return false;
            }

            // OnExecute may destroy the entity and return this very action to the pool.
            bool running = action.OnExecute(deltaTime);
            if (lease != lifetime || runningAction != action) return false;
            action.SetRunning(running);
            if (running) return false;

            var effects = action.Effects;
            if (currentActionIndex < resultActions.Count) currentActionIndex++;
            ExitAction();
            if (lease != lifetime) return false;
            var state = WorldState;
            state.Apply(effects);
            if (!state.SameState(WorldState))
            {
                WorldState = state;
                Revision++;
            }
            return false;
        }

        public void Update(float deltaTime) => Tick(deltaTime, null, default);

        internal void TickFixed(float deltaTime, GOAPPlanningBatch batch, EffEntity owner) => Tick(deltaTime, batch, owner);

        private void Tick(float deltaTime, GOAPPlanningBatch batch, EffEntity owner)
        {
            if (planner == null || updating) return;
            int lease = lifetime;
            updating = true;
            try
            {
                int revision = Revision;
                var result = batch == null ? GOAPResult.None : batch.TryTake(owner, this, currentGoal, actions, nextPlan);
                if (lease != lifetime) return;
                bool invalid = currentGoal != null && !currentGoal.IsValid();
                if (lease != lifetime) return;
                if (result == GOAPResult.Ready && revision != Revision) result = GOAPResult.Stale;
                if (!invalid && result == GOAPResult.Ready)
                {
                    if (ApplyPlan()) planner.NotifyFinished();
                    if (!PlanStillCurrent(lease, revision)) return;
                }

                if (environmentalChanges) replanTimer += deltaTime;
                bool request = invalid || result == GOAPResult.Stale || (environmentalChanges && replanTimer >= ReplanInterval);
                if (request)
                {
                    environmentalChanges = false;
                    replanTimer = 0;
                    if (!SelectGoal(lease)) return;
                    if (batch == null)
                    {
                        if (!PlanNow(lease)) return;
                        request = false;
                    }
                    else
                    {
                        // 仅续跑合法的当前动作，不再进入旧路径中的下一项。
                        ClearPath();
                        if (WorldState.Satisfies(currentGoal.DesiredState)) ExitAction();
                    }
                }

                if (lease != lifetime || currentGoal == null) return;
                bool failed = ExecutePlan(deltaTime, lease);
                if (lease != lifetime || currentGoal == null || (!failed && !request)) return;
                // The snapshot includes action/state edits, but new goals still need priority selection.
                environmentalChanges = goalsChanged;
                replanTimer = 0;
                if (batch == null) PlanNow(lease);
                else batch.Request(owner, this, currentGoal, actions);
            }
            finally
            {
                if (lifetime == lease) updating = false;
            }
        }

        public override string ToString()
        {
            if (resultActions == null) return string.Empty;
            string debug = "";
            foreach (var action in resultActions)
            {
                debug += "->" + action.GetType().Name;
            }

            return debug;
        }

        public void Dispose()
        {
            if (planner == null) return;
            var oldPlanner = planner;
            planner = null;
            binding = 0;
            lifetime++;
            Revision++;
            StopGoal();
            foreach (var goal in goals)
            {
                ReferencePool.Release(goal);
            }

            foreach (var action in actions)
            {
                action.Agent = null;
                ReferencePool.Release(action);
            }

            ListPool<IGOAPGoal>.Release(goals);
            DictPool<Type, IGOAPGoal>.Release(goalsDict);
            ListPool<GOAPActionBase>.Release(actions);
            DictPool<Type, GOAPActionBase>.Release(actionsDict);
            ListPool<GOAPActionBase>.Release(resultActions);
            ListPool<GOAPActionBase>.Release(nextPlan);
            ReferencePool.Release(oldPlanner);
            goals = null;
            goalsDict = null;
            actions = null;
            actionsDict = null;
            resultActions = null;
            nextPlan = null;
            WorldState = GOAPState.Empty;
            ReplanInterval = 1f;
            replanTimer = 0;
            environmentalChanges = false;
            goalsChanged = false;
            updating = false;
        }
    }
}
