using CommunityToolkit.Mvvm.ComponentModel;
using XmlEditor.Core.Editing;
using XmlEditor.Core.Model;

namespace XmlEditor.App.Mvvm;

public sealed partial class AttributeRowViewModel : ObservableObject
{
    private readonly XmlNodeRecord _owner;
    private readonly EditCommandManager _commands;
    private readonly string _originalName;

    public AttributeRowViewModel(XmlNodeRecord owner, XmlAttributeRecord attr, EditCommandManager commands)
    {
        _owner = owner;
        _commands = commands;
        _originalName = attr.QualifiedName;
        _name = attr.QualifiedName;
        _value = attr.Value;
    }

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _value;

    public void Commit()
    {
        if (Name != _originalName)
        {
            // rename: remove old, add new with current value
            _commands.Execute(new SetAttributeCommand(_owner, _originalName, null));
            _commands.Execute(new SetAttributeCommand(_owner, Name, Value));
        }
        else
        {
            _commands.Execute(new SetAttributeCommand(_owner, Name, Value));
        }
    }
}
