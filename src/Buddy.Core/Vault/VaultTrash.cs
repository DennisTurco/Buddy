using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// Notes and pages deleted from Buddy are not erased: they go to the ".trash" folder at the vault's root, the same
/// place Obsidian's "Move to Obsidian trash" uses, so they can be recovered from there.
/// </summary>
public static class VaultTrash
{
    public const string Folder = ".trash";

    /// <summary>Moves a file or folder of the project to the trash, with a number when the name is taken; returns the new path.</summary>
    public static string Move(string projectPath, string path)
    {
        var trash = Path.Combine(FlowTemplate.VaultRootOf(projectPath), Folder);
        Directory.CreateDirectory(trash);
        var isFile = File.Exists(path);
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = isFile ? Path.GetExtension(path) : "";
        var target = Path.Combine(trash, name + extension);
        for (var i = 2; File.Exists(target) || Directory.Exists(target); i++)
        {
            target = Path.Combine(trash, $"{name} ({i}){extension}");
        }

        if (isFile)
        {
            File.Move(path, target);
        }
        else
        {
            Directory.Move(path, target);
        }

        return target;
    }
}
