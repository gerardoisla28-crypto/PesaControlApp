using System.Windows;
using System.Windows.Controls;
using PesaControl.Core.Models;
using PesaControl.Core.Security;
using PesaControl.Data.Data;

namespace PesaControl.UI;

public partial class InitialAdminWindow : Window
{
    private readonly DatabaseService _database;
    public bool Completed { get; private set; }
    public string? CreatedUsername { get; private set; }

    private const string Role = UserRoles.SuperAdmin;

    /// <param name="existingUsers">La base ya tiene usuarios (de una versión anterior) pero ningún SuperAdmin.</param>
    public InitialAdminWindow(DatabaseService database, bool existingUsers = false)
    {
        InitializeComponent();
        _database = database;
        PasswordLabel.Text = $"Contraseña (mínimo {PasswordPolicy.MinLength(Role)} caracteres) *";
        if (existingUsers)
            IntroText.Text = "Esta base de datos no tiene superadministrador. Créelo ahora (solo se pide una vez): " +
                             "es la cuenta que configura el puesto y administra a los administradores. Los usuarios actuales se mantienen.";

        UsernameBox.TextChanged += (_, _) => UsernameError.Text = "";
        FullNameBox.TextChanged += (_, _) => FullNameError.Text = "";
        PasswordBox.PasswordChanged += (_, _) => PasswordError.Text = "";
        ConfirmPasswordBox.PasswordChanged += (_, _) => ConfirmPasswordError.Text = "";
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        var username = UsernameBox.Text.Trim();
        var fullName = FullNamePolicy.Normalize(FullNameBox.Text);

        UsernameError.Text = UsernamePolicy.IsValid(username) ? "" : UsernamePolicy.Describe();
        FullNameError.Text = !FullNamePolicy.HasNameAndSurname(fullName) ? "Ingrese nombre y apellido."
            : !FullNamePolicy.HasOnlyValidChars(fullName) ? FullNamePolicy.DescribeInvalidChars()
            : FullNamePolicy.IsTooLong(fullName) ? FullNamePolicy.DescribeTooLong() : "";
        PasswordError.Text = PasswordPolicy.IsValid(Role, PasswordBox.Password)
            ? "" : PasswordPolicy.Describe(Role);
        ConfirmPasswordError.Text = PasswordBox.Password == ConfirmPasswordBox.Password
            ? "" : "Las contraseñas no coinciden.";

        Control? firstInvalid =
            FullNameError.Text != "" ? FullNameBox :
            UsernameError.Text != "" ? UsernameBox :
            PasswordError.Text != "" ? PasswordBox :
            ConfirmPasswordError.Text != "" ? ConfirmPasswordBox : null;
        if (firstInvalid is not null)
        {
            firstInvalid.Focus();
            return;
        }

        try
        {
            await _database.ProvisionSuperAdminAsync(username, PasswordBox.Password, fullName);
            Completed = true;
            CreatedUsername = username;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
        }
    }
}
