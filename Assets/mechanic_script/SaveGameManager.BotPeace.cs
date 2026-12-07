public partial class SaveGameManager
{
    public static bool ValidateBotPeaceSave(SaveData save, out string reason)
    {
        // Eski bot planları çalıştırılmaz. Kullanılmayan plan alanları ortak dünya
        // kaydının yüklenmesini engellememeli; ortak alanların doğrulaması LoadGame'dedir.
        reason = save == null ? "Kayıt verisi bulunamadı; dünya durumu değiştirilmedi." : "";
        return save != null;
    }
}
