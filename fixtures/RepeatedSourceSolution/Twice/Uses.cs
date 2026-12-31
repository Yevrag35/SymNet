namespace Twice;

// Everything here is allowed more than once, so the code has no errors even though the project lists this file twice.
[Marker(Names.Text)]
[Marker("other"), Marker(Names.Text)]
public partial class Uses
{
}
