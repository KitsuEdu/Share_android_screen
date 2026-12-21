namespace WiredScreen.Display.Smart;

/// <summary>Verifies the new config after reload and restores the original bytes if verification fails.</summary>
public static class MttVddProvisioningTransaction
{
    public static async Task RunAsync(byte[] original, byte[] candidate, Func<byte[]> read, Action<byte[]> replace,
        Func<Task> restart, Func<bool, Task> verify)
    {
        if (!read().AsSpan().SequenceEqual(original))
            throw new InvalidOperationException("XML đã thay đổi trước khi ghi.");
        replace(candidate);
        try
        {
            await restart();
            await verify(true);
        }
        catch (Exception failure)
        {
            try
            {
                if (!read().AsSpan().SequenceEqual(candidate))
                    throw new InvalidOperationException("XML đã thay đổi bên ngoài. Cần kiểm tra bản sao trước khi khôi phục.");
                replace(original);
                await restart();
                await verify(false);
            }
            catch (Exception rollback)
            {
                throw new AggregateException("Giao dịch thất bại và chưa xác minh được khôi phục.", failure, rollback);
            }
            throw new InvalidOperationException($"Đã khôi phục XML và restart lại MttVDD. {failure.Message}", failure);
        }
    }
}
