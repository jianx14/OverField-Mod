using System.Text.RegularExpressions;
namespace BilibiliScreenModule;
// Only supplies the private pattern referenced by unchanged MediaPlaylist.cs. No source transport is instantiated.
public sealed partial class BilibiliSource
{
    private static readonly Regex BvidPattern = new(@"\ABV[0-9A-Za-z]{10}\z", RegexOptions.CultureInvariant);
}
