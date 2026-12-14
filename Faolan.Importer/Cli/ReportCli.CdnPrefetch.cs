using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Rdb;

namespace Faolan.Importer.Cli
{
	// `--report cdn-prefetch` - every RDB record the client fetches on demand (le.idx file 0xFF), counted against what
	// the content mirror (Faolan.Web.Content) already holds; with `--report-arg fetch`, fetched through the mirror so
	// it stores the rest.
	//
	// The client ships only part of its data in the NN.rdbdata packs and pulls the rest from the content server the
	// first time it needs a record (a mount's creature, an NPC's model). The mirror keeps every blob it serves, so a
	// record fetched once keeps working with no upstream; one never fetched does not. Walking the index and fetching
	// every 0xFF entry makes the store a complete copy.
	public static partial class ReportCli
	{
		// The store's layout under its root: the mirror's "gameupdate" tag, then the CDN's own path for an on-demand
		// RDB record, which RdbReader.CdnUrl builds from the same md5.
		private static string StoredBlobPath(string store, byte[] hash)
		{
			var hex = Convert.ToHexStringLower(hash);
			return Path.Combine(store, "gameupdate", "upm", "rdb", "res", hex[..2], hex.Substring(2, 1), hex[3..]);
		}

		// The store is the mirror's own Cdn:Store setting, read from the same configuration the mirror reads, so both
		// resolve it against the same working directory (the repo root, as the README runs them).
		private static async Task<int> CdnPrefetch(string rdbDir, string store, string? arg)
		{
			var parts = (arg ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			var fetch = parts.Contains("fetch");
			if (!Directory.Exists(store))
			{
				Console.Error.WriteLine($"cdn-prefetch: no mirror store at '{Path.GetFullPath(store)}' (the Cdn:Store setting; override with --Cdn:Store <dir>).");
				return 1;
			}

			using var rdb = OpenRdb(rdbDir);
			var remote = rdb.Entries.Where(e => !e.IsLocal && e.Hash.Length >= 16).ToList();
			// A blob is content-addressed, so two entries naming one md5 are one download.
			var blobs = remote.GroupBy(e => Convert.ToHexStringLower(e.Hash)).Select(g => g.First()).ToList();
			var stored = blobs.Where(e => File.Exists(StoredBlobPath(store, e.Hash))).ToList();
			var missing = blobs.Where(e => !File.Exists(StoredBlobPath(store, e.Hash))).ToList();

			// The index's size for a 0xFF entry is the blob as served; checked against the blobs already stored, so the
			// download estimate below is measured rather than assumed.
			var sizeMatches = stored.Count(e => new FileInfo(StoredBlobPath(store, e.Hash)).Length == e.Size);

			Console.WriteLine($"=== on-demand RDB records (le.idx file 0xFF) vs the mirror store at {Path.GetFullPath(store)} ===");
			Console.WriteLine($"entries {remote.Count:N0}, distinct blobs {blobs.Count:N0}, {Mb(blobs.Sum(e => (long)e.Size))} in all");
			Console.WriteLine($"already stored: {stored.Count:N0} blobs, {Mb(stored.Sum(e => (long)e.Size))} (index size matches the stored file on {sizeMatches:N0})");
			Console.WriteLine($"missing:        {missing.Count:N0} blobs, {Mb(missing.Sum(e => (long)e.Size))}");
			Console.WriteLine();
			Console.WriteLine($"{"type",10} {"blobs",8} {"MB",10} {"missing",8} {"missing MB",11}");
			foreach (var g in blobs.GroupBy(e => e.Type).OrderByDescending(g => g.Sum(e => (long)e.Size)))
			{
				var miss = g.Where(e => !File.Exists(StoredBlobPath(store, e.Hash))).ToList();
				Console.WriteLine($"{g.Key,10} {g.Count(),8:N0} {g.Sum(e => (long)e.Size) / 1048576.0,10:F1} {miss.Count,8:N0} {miss.Sum(e => (long)e.Size) / 1048576.0,11:F1}");
			}

			if (!fetch)
			{
				Console.WriteLine();
				Console.WriteLine("Counted only; nothing was downloaded. --report-arg fetch fetches the missing blobs through the mirror.");
				return 0;
			}

			// Fetched through the mirror rather than written here: the mirror owns the store's layout, and a fetch through it
			// is exactly what the client does on a miss. The mirror writes the blob before it answers, so a stored file
			// after a success response is the proof the fetch landed.
			var sample = missing.FirstOrDefault();
			if (sample != default && rdb.CdnUrl(sample) == null)
			{
				Console.Error.WriteLine("cdn-prefetch: no CDN base - set Cdn:PublicAddress or pass --rdb-proxy <mirror>/gameupdate/upm/rdb.");
				return 1;
			}

			using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
			int done = 0, failed = 0;
			long bytes = 0;
			var failures = new List<string>();
			await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (e, ct) =>
			{
				var url = rdb.CdnUrl(e)!;
				try
				{
					using var resp = await http.GetAsync(url, ct);
					var body = await resp.Content.ReadAsByteArrayAsync(ct);
					if (resp.IsSuccessStatusCode && File.Exists(StoredBlobPath(store, e.Hash)))
						Interlocked.Add(ref bytes, body.Length);
					else
					{
						Interlocked.Increment(ref failed);
						lock (failures)
							failures.Add($"{e.Type}:{e.Id} {(int)resp.StatusCode}");
					}
				}
				catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
				{
					Interlocked.Increment(ref failed);
					lock (failures)
						failures.Add($"{e.Type}:{e.Id} {ex.GetType().Name}");
				}

				var n = Interlocked.Increment(ref done);
				if (n % 500 == 0)
					Console.WriteLine($"  {n:N0}/{missing.Count:N0} ({Mb(Interlocked.Read(ref bytes))}, {failed:N0} failed)");
			});

			Console.WriteLine($"fetched {done - failed:N0} of {missing.Count:N0} blobs, {Mb(bytes)}; {failed:N0} failed.");
			foreach (var f in failures.Take(20))
				Console.WriteLine($"  failed {f}");
			return failed == 0 ? 0 : 1;
		}

		private static string Mb(long bytes)
		{
			return $"{bytes / 1048576.0:N1} MB";
		}
	}
}
