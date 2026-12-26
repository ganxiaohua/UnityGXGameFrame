using GameFrame.Runtime;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace GameFrame.Runtime
{
    public enum GOAPSearchStatus
    {
        NoPath,
        Success,
        InvalidMaxNodeCount,
        InvalidActionCount,
        InvalidActionCost,
        NodeLimitReached,
        InvalidParentIndex,
        CyclicParentChain
    }
}

[BurstCompile]
public struct SearchAlgorithms : IJob
{
    private float minimumActionCost;

    [ReadOnly] public NativeArray<GOAPState> Preconditions;
    [ReadOnly] public NativeArray<GOAPState> Effects;
    [ReadOnly] public NativeArray<float> Cost;
    [WriteOnly] public NativeReference<GOAPSearchStatus> Status;
    public NativeList<int> ActionPathIndex;

    public NativeList<GOAPPlanNode> OpenList;

    public NativeHashSet<int> CloseList;
    public GOAPState GoalState;
    public GOAPState WorldState;
    public int ActionCount;
    public int MaxNodeCount;
    public int StartIndex;

    public void Execute()
    {
        var status = Search();
        if (Status.IsCreated)
            Status.Value = status;
    }

    private GOAPSearchStatus Search()
    {
        ActionPathIndex.Clear();
        OpenList.Clear();
        CloseList.Clear();
        StartIndex = -1;

        if (MaxNodeCount <= 0)
            return GOAPSearchStatus.InvalidMaxNodeCount;

        if (ActionCount < 0 || ActionCount > Preconditions.Length || ActionCount > Effects.Length ||
            ActionCount > Cost.Length)
            return GOAPSearchStatus.InvalidActionCount;

        if (!InitializeMinimumActionCost())
            return GOAPSearchStatus.InvalidActionCost;

        var rootNode = new GOAPPlanNode(GoalState, -1, -1, 0f, Heuristic(GoalState, WorldState));
        OpenList.Add(rootNode);

        while (TryGetLowestCostOpenNode(out int currentNodeIndex))
        {
            var currentNode = OpenList[currentNodeIndex];
            CloseList.Add(currentNodeIndex);

            if (WorldState.HasAll(currentNode.State))
            {
                StartIndex = currentNodeIndex;
                return BuildActionPath();
            }

            for (int actionIndex = 0; actionIndex < ActionCount; actionIndex++)
            {
                if (!currentNode.State.TryRegress(Effects[actionIndex], Preconditions[actionIndex], out var regressedState))
                {
                    continue;
                }

                float newCost = currentNode.Cost + Cost[actionIndex];
                if (float.IsNaN(newCost) || float.IsInfinity(newCost))
                    continue;

                float heuristic = Heuristic(regressedState, WorldState);
                int existingNodeIndex = FindStateNode(regressedState);
                if (existingNodeIndex >= 0)
                {
                    var existingNode = OpenList[existingNodeIndex];
                    if (newCost >= existingNode.Cost)
                        continue;

                    existingNode.ParentIndex = currentNodeIndex;
                    existingNode.ActionIndex = actionIndex;
                    existingNode.Cost = newCost;
                    existingNode.Heuristic = heuristic;
                    OpenList[existingNodeIndex] = existingNode;

                    CloseList.Remove(existingNodeIndex);
                    continue;
                }

                if (OpenList.Length >= MaxNodeCount)
                {
                    ActionPathIndex.Clear();
                    StartIndex = -1;
                    return GOAPSearchStatus.NodeLimitReached;
                }

                OpenList.Add(new GOAPPlanNode(regressedState, currentNodeIndex, actionIndex, newCost, heuristic));
            }
        }

        return GOAPSearchStatus.NoPath;
    }

    private bool InitializeMinimumActionCost()
    {
        bool hasAction = false;
        minimumActionCost = 0f;

        for (int i = 0; i < ActionCount; i++)
        {
            float actionCost = Cost[i];
            if (actionCost < 0f || float.IsNaN(actionCost) || float.IsInfinity(actionCost))
                return false;

            if (!hasAction || actionCost < minimumActionCost)
            {
                minimumActionCost = actionCost;
                hasAction = true;
            }
        }

        return true;
    }

    private bool TryGetLowestCostOpenNode(out int nodeIndex)
    {
        nodeIndex = -1;

        for (int i = 0; i < OpenList.Length; i++)
        {
            if (CloseList.Contains(i))
                continue;

            if (nodeIndex < 0 || IsLowerCost(OpenList[i], OpenList[nodeIndex]))
                nodeIndex = i;
        }

        return nodeIndex >= 0;
    }

    private static bool IsLowerCost(GOAPPlanNode candidate, GOAPPlanNode currentBest)
    {
        if (!Mathf.Approximately(candidate.TotalCost, currentBest.TotalCost))
            return candidate.TotalCost < currentBest.TotalCost;

        return candidate.Heuristic < currentBest.Heuristic;
    }

    private int FindStateNode(GOAPState state)
    {
        for (int i = 0; i < OpenList.Length; i++)
        {
            if (OpenList[i].State.HasSameRequirements(state))
                return i;
        }

        return -1;
    }

    public float Heuristic(GOAPState requiredState, GOAPState worldState)
    {
        return worldState.Satisfies(requiredState) ? 0f : minimumActionCost;
    }

    private GOAPSearchStatus BuildActionPath()
    {
        int nodeIndex = StartIndex;

        for (int step = 0; step < OpenList.Length; step++)
        {
            if ((uint) nodeIndex >= (uint) OpenList.Length)
            {
                ActionPathIndex.Clear();
                return GOAPSearchStatus.InvalidParentIndex;
            }

            var node = OpenList[nodeIndex];
            if (node.ActionIndex == -1)
                return GOAPSearchStatus.Success;

            ActionPathIndex.Add(node.ActionIndex);
            nodeIndex = node.ParentIndex;
        }

        ActionPathIndex.Clear();
        return GOAPSearchStatus.CyclicParentChain;
    }

    internal static void Report(GOAPSearchStatus status, int maxNodeCount)
    {
        switch (status)
        {
            case GOAPSearchStatus.InvalidMaxNodeCount:
                Debug.LogError("GOAP MaxNodeCount must be greater than zero.");
                break;
            case GOAPSearchStatus.InvalidActionCount:
                Debug.LogError("GOAP ActionCount is outside the supplied action data range.");
                break;
            case GOAPSearchStatus.InvalidActionCost:
                Debug.LogError("GOAP action cost must be finite and non-negative.");
                break;
            case GOAPSearchStatus.NodeLimitReached:
                Debug.LogError($"GOAP search reached the node limit ({maxNodeCount}); the truncated plan was discarded.");
                break;
            case GOAPSearchStatus.InvalidParentIndex:
                Debug.LogError("GOAP plan contains an invalid parent index.");
                break;
            case GOAPSearchStatus.CyclicParentChain:
                Debug.LogError("GOAP plan contains a cyclic parent chain.");
                break;
        }
    }
}
