using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Parsing;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class OnvifMetadataParserTests
{
    private const string XInternalData = "tnsaxis:CameraApplicationPlatform/ObjectAnalytics/xinternal_data";

    [Theory]
    [InlineData("eventsAxis.xml", 200, 64, 0)]
    [InlineData("eventsAxis2.xml", 505, 364, 5)]
    public void Sample_files_produce_reference_counts(string file, int notifications, int xinternal, int eventIntervals)
    {
        var result = Samples.Parser().Parse(Samples.Read(file));

        Assert.Equal(notifications, result.NotificationCount);
        Assert.Equal(xinternal, result.Records.Count(r => r.Topic == XInternalData));
        Assert.Equal(eventIntervals, result.Records.Count(r => r.AnalyticsEventType == "EventInterval"));
        Assert.Equal(0, result.FrameCount);
        Assert.Equal(Enumerable.Range(0, result.Records.Count), result.Records.Select(r => r.Index));
    }

    [Fact]
    public void EventInterval_values_are_reproduced_without_inference()
    {
        var intervals = Samples.Parser().Parse(Samples.Read("eventsAxis2.xml")).Records
            .Where(r => r.AnalyticsEventType == "EventInterval")
            .OrderBy(r => r.ScenarioKey)
            .ToList();

        Assert.Equal(new[] { "1", "2", "3", "4", "5" }, intervals.Select(r => r.ScenarioKey));
        foreach (var record in intervals)
        {
            string Data(string name) => record.Items.Single(i => i.Group == MessageItemGroup.Data && i.Name == name).Value!;

            Assert.Equal(PropertyOperation.Absent, record.Operation);
            Assert.Null(record.OperationRaw);
            Assert.Equal("0", Data("minTruck"));
            Assert.Equal("1", Data("maxTruck"));
            Assert.Equal("1", Data("averageTruck"));
            Assert.Equal("2026-12-07T18:04:00.000-0300", Data("start"));
            Assert.Equal("2026-12-07T18:05:00.000-0300", Data("end"));
            Assert.Equal("OccupancyInArea", Data("scenarioType"));
        }

        Assert.Equal("Roxo Fixo", intervals.Single(r => r.ScenarioKey == "5").Items.Single(i => i.Name == "scenario").Value);
    }

    [Fact]
    public void Operations_in_sample_are_only_Initialized_or_absent()
    {
        var records = Samples.Parser().Parse(Samples.Read("eventsAxis2.xml")).Records;

        Assert.Equal(136, records.Count(r => r.Operation == PropertyOperation.Initialized));
        Assert.Equal(369, records.Count(r => r.Operation == PropertyOperation.Absent));
        Assert.DoesNotContain(records, r => r.Operation == PropertyOperation.Changed);
    }

    [Fact]
    public void Topic_is_resolved_by_namespace_uri_regardless_of_prefix()
    {
        var xml = Samples.Stream(Samples.Notification(
            "on:Device/ax:IO/VirtualInput",
            "UtcTime=\"2026-12-04T14:12:18.703278Z\" PropertyOperation=\"Changed\"",
            "<tt:Source/><tt:Data><tt:SimpleItem Name=\"active\" Value=\"1\"/></tt:Data>",
            "xmlns:on=\"http://www.onvif.org/ver10/topics\" xmlns:ax=\"http://www.axis.com/2009/event/topics\""));

        var record = Samples.Parser().Parse(Samples.Utf8(xml)).Records.Single();

        Assert.Equal("on:Device/ax:IO/VirtualInput", record.TopicRaw);
        Assert.Equal("tns1:Device/tnsaxis:IO/VirtualInput", record.Topic);
        Assert.Equal(PropertyOperation.Changed, record.Operation);
        Assert.Equal(new DateTime(2026, 12, 4, 14, 12, 18, DateTimeKind.Utc).AddTicks(7032780), record.CameraTimeUtc);
    }

    [Fact]
    public void Unknown_topic_namespace_is_kept_with_uri()
    {
        var xml = Samples.Stream(Samples.Notification("x:Custom/Thing", "", "", "xmlns:x=\"urn:vendor:topics\""));

        Assert.Equal("{urn:vendor:topics}Custom/Thing", Samples.Parser().Parse(Samples.Utf8(xml)).Records.Single().Topic);
    }

    [Theory]
    [InlineData("changed", PropertyOperation.Changed)]
    [InlineData("INITIALIZED", PropertyOperation.Initialized)]
    [InlineData("Deleted", PropertyOperation.Deleted)]
    [InlineData("Weird", PropertyOperation.Unknown)]
    public void Operation_is_case_insensitive_and_raw_is_preserved(string raw, PropertyOperation expected)
    {
        var xml = Samples.Stream(Samples.Notification("tns1:Device/Trigger/Relay", $"PropertyOperation=\"{raw}\"", ""));

        var record = Samples.Parser().Parse(Samples.Utf8(xml)).Records.Single();

        Assert.Equal(expected, record.Operation);
        Assert.Equal(raw, record.OperationRaw);
    }

    [Fact]
    public void Repeated_names_and_empty_or_missing_values_are_preserved()
    {
        var xml = Samples.Stream(Samples.Notification("tns1:Device/Trigger/Relay", "", 
            "<tt:Data><tt:SimpleItem Name=\"v\" Value=\"a\"/><tt:SimpleItem Name=\"v\" Value=\"\"/><tt:SimpleItem Name=\"v\"/>" +
            "<tt:ElementItem Name=\"e\"><x xmlns=\"urn:x\">1</x></tt:ElementItem></tt:Data>"));

        var items = Samples.Parser().Parse(Samples.Utf8(xml)).Records.Single().Items;

        Assert.Equal(new[] { 0, 1, 2, 3 }, items.Select(i => i.Ordinal));
        Assert.Equal(new string?[] { "a", "", null }, items.Take(3).Select(i => i.Value));
        Assert.True(items[3].IsElementItem);
        Assert.Contains("urn:x", items[3].Value);
    }

    [Fact]
    public void ScenarioAny_and_threshold_are_identified_without_dock_mapping()
    {
        var records = Samples.Parser().Parse(Samples.Read("eventsAxis2.xml")).Records;

        var any = records.Single(r => r.ScenarioKey == "ANY");
        Assert.Equal("", any.AnalyticsEventType);
        Assert.Equal(1, any.AnalyticsDevice);
        Assert.Equal(5, records.Count(r => r.AnalyticsEventType == "Threshold"));
        Assert.Null(records.Single(r => r.Topic == "tns1:Device/Trigger/Relay").ScenarioKey);
    }

    [Fact]
    public void Scene_frames_are_detected()
    {
        var xml = "<tt:MetadataStream xmlns:tt=\"http://www.onvif.org/ver10/schema\"><tt:VideoAnalytics>" +
                  "<tt:Frame UtcTime=\"2026-12-07T21:05:00.1Z\"/><tt:Frame UtcTime=\"2026-12-07T21:05:00.2Z\"/>" +
                  "</tt:VideoAnalytics></tt:MetadataStream>";

        var result = Samples.Parser().Parse(Samples.Utf8(xml));

        Assert.Equal(2, result.FrameCount);
        Assert.Equal(0, result.NotificationCount);
    }

    [Fact]
    public void Dtd_and_external_entities_are_rejected()
    {
        var xml = "<?xml version=\"1.0\"?><!DOCTYPE r [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><r>&x;</r>";

        Assert.Throws<MetadataParseException>(() => Samples.Parser().Parse(Samples.Utf8(xml)));
    }

    [Fact]
    public void Document_above_limit_is_rejected()
    {
        var parser = new OnvifMetadataParser(Microsoft.Extensions.Options.Options.Create(
            new Core.Configuration.ParserSettings { MaxDocumentBytes = 100 }));

        Assert.Throws<MetadataParseException>(() => parser.Parse(Samples.Read("eventsAxis.xml")));
    }
}
