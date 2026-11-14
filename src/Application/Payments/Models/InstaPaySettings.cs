namespace Application.Payments.Models;

public class InstaPaySettings
{
    public const string SectionName = "InstaPaySettings";

    public string AccountHandle { get; set; } = "adhamtarek1144@instapay";
    public string PhoneNumber { get; set; } = "01555707915";
    public string PaymentLink { get; set; } = "https://ipn.eg/S/adhamtarek1144/instapay/8II4oY";
    public string AccountName { get; set; } = "Adham Tarek";
    public string Instructions { get; set; } = 
        "1. حول المبلغ المطلوب عبر تطبيق انستاباي إلى adhamtarek1144@instapay أو رقم 01555707915 أو الرابط المباشر.\n" +
        "2. التقط سكرين شوت لإيصال التحويل الناجح.\n" +
        "3. ارفع صورة الإيصال واكتب رقم المحفظة أو اسم الحساب المحول منه.\n" +
        "4. سيتم مراجعة الطلب وتفعيل الكورسات في حسابك فوراً.";
}
