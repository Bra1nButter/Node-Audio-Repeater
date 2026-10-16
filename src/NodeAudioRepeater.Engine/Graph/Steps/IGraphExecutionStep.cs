namespace NodeAudioRepeater.Engine.Graph.Steps;

public interface IGraphExecutionStep
{
    string StepName { get; }
    void Execute(GraphExecutionContext context);
}
