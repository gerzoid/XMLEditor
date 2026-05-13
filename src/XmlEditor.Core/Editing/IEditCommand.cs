namespace XmlEditor.Core.Editing;

public interface IEditCommand
{
    string Description { get; }
    void Apply();
    void Undo();
}
