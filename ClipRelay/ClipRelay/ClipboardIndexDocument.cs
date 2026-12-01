namespace ClipRelay
{
	public sealed record ClipboardIndexDocument(IReadOnlyList<ClipboardItemSummary> Items, string[] PendingDeletionIds)
	{
		public ClipboardIndexDocument AddItem(ClipboardItemSummary item, int maxItems)
		{
			var items = Items.Append(item).ToArray();
			if (items.Length <= maxItems)
			{
				return this with { Items = items };
			}

			// Stable sorting keeps the order of insertion for items with the same timestamp.
			var expiredIds = items.OrderBy(existing => existing.UploadedAt)
				.Take(items.Length - maxItems).Select(existing => existing.Id).ToHashSet(StringComparer.Ordinal);
			return new ClipboardIndexDocument(
				items.Where(existing => !expiredIds.Contains(existing.Id)).ToArray(),
				PendingDeletionIds.Concat(expiredIds).ToArray());
		}

		public bool Contains(string id)
		{
			return Items.Any(item => item.Id == id) || PendingDeletionIds.Contains(id, StringComparer.Ordinal);
		}
	}
}
