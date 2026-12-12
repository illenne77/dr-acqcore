using AcqCore.App.Workflow;
using S = AcqCore.App.Workflow.WorkflowState;
using T = AcqCore.App.Workflow.WorkflowTrigger;

namespace AcqCore.App.Tests;

public class WorkflowStateMachineTests
{
    // 설계서 5장의 전이 규칙 전체.
    public static readonly TheoryData<S, T, S> Allowed = new()
    {
        { S.Idle, T.SelectStudy, S.PatientSelected },
        { S.PatientSelected, T.SelectStudy, S.PatientSelected },
        { S.PatientSelected, T.DevicesReady, S.Ready },
        { S.Ready, T.StartExposure, S.Exposing },
        { S.Exposing, T.ImageReceived, S.Processing },
        { S.Processing, T.ProcessingCompleted, S.Review },
        { S.Review, T.Retake, S.Ready },
        { S.Review, T.Send, S.Sending },
        { S.Sending, T.SendCompleted, S.Done },
        { S.Done, T.NextStudy, S.Idle },
        { S.PatientSelected, T.CancelStudy, S.Idle },
        { S.Ready, T.CancelStudy, S.Idle },
        { S.Review, T.CancelStudy, S.Idle },
        { S.Sending, T.SaveFailed, S.Review },
        { S.Idle, T.StartCalibration, S.Calibrating },
        { S.Calibrating, T.CalibrationCompleted, S.Idle },
        { S.Fault, T.FaultCleared, S.Idle },
    };

    /// <summary>허용된 전이만 따라가서 주어진 상태에 놓인 상태 기계를 만든다.</summary>
    private static WorkflowStateMachine At(S state)
    {
        var machine = new WorkflowStateMachine();
        T[] path = state switch
        {
            S.Idle => [],
            S.PatientSelected => [T.SelectStudy],
            S.Ready => [T.SelectStudy, T.DevicesReady],
            S.Exposing => [T.SelectStudy, T.DevicesReady, T.StartExposure],
            S.Processing => [T.SelectStudy, T.DevicesReady, T.StartExposure, T.ImageReceived],
            S.Review => [T.SelectStudy, T.DevicesReady, T.StartExposure, T.ImageReceived, T.ProcessingCompleted],
            S.Sending => [T.SelectStudy, T.DevicesReady, T.StartExposure, T.ImageReceived, T.ProcessingCompleted, T.Send],
            S.Done => [T.SelectStudy, T.DevicesReady, T.StartExposure, T.ImageReceived, T.ProcessingCompleted, T.Send, T.SendCompleted],
            S.Calibrating => [T.StartCalibration],
            S.Fault => [T.DeviceFault],
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        };
        foreach (T trigger in path)
        {
            Assert.True(machine.TryFire(trigger));
        }
        Assert.Equal(state, machine.State);
        return machine;
    }

    [Theory]
    [MemberData(nameof(Allowed))]
    public void Allowed_transition_moves_to_the_expected_state(S from, T trigger, S to)
    {
        WorkflowStateMachine machine = At(from);
        Assert.True(machine.CanFire(trigger));
        Assert.True(machine.TryFire(trigger));
        Assert.Equal(to, machine.State);
    }

    [Fact]
    public void Every_other_combination_is_refused_and_leaves_the_state_alone()
    {
        var allowed = Allowed.Select(row => ((S)row[0], (T)row[1])).ToHashSet();
        foreach (S state in Enum.GetValues<S>())
        {
            foreach (T trigger in Enum.GetValues<T>())
            {
                if (trigger == T.DeviceFault || allowed.Contains((state, trigger)))
                {
                    continue;
                }
                WorkflowStateMachine machine = At(state);
                Assert.False(machine.CanFire(trigger), $"{state} + {trigger}");
                Assert.False(machine.TryFire(trigger), $"{state} + {trigger}");
                Assert.Equal(state, machine.State);
            }
        }
    }

    [Fact]
    public void Device_fault_goes_to_Fault_from_every_state_except_Fault()
    {
        foreach (S state in Enum.GetValues<S>())
        {
            WorkflowStateMachine machine = At(state);
            bool fired = machine.TryFire(T.DeviceFault, "시험");
            Assert.Equal(state != S.Fault, fired);
            Assert.Equal(S.Fault, machine.State);
        }
    }

    [Fact]
    public void Transitions_are_reported_in_order_with_reason()
    {
        var machine = new WorkflowStateMachine();
        var seen = new List<WorkflowTransition>();
        machine.Transitioned += seen.Add;

        machine.TryFire(T.SelectStudy, "ACC-1");
        machine.TryFire(T.Retake); // 거절됨: 알림 없음
        machine.TryFire(T.DeviceFault, "끊김");

        Assert.Equal(2, seen.Count);
        Assert.Equal(new WorkflowTransition(S.Idle, S.PatientSelected, T.SelectStudy, "ACC-1"), seen[0]);
        Assert.Equal(new WorkflowTransition(S.PatientSelected, S.Fault, T.DeviceFault, "끊김"), seen[1]);
    }

    [Fact]
    public void Competing_requests_are_handled_one_at_a_time()
    {
        // 여러 스레드가 동시에 같은 전이를 요청해도 한 번만 받아들인다.
        for (int round = 0; round < 50; round++)
        {
            WorkflowStateMachine machine = At(S.Ready);
            int accepted = 0;
            Parallel.For(0, 8, _ =>
            {
                if (machine.TryFire(T.StartExposure))
                {
                    Interlocked.Increment(ref accepted);
                }
            });
            Assert.Equal(1, accepted);
            Assert.Equal(S.Exposing, machine.State);
        }
    }
}
