using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Plugins;

/// <summary>Shared registry key for host route factories and non-executable page data.</summary>
public interface IPageProvider { }

/// <summary>Only plain text and an optional host route. Never a command, URI or markup.</summary>
public sealed class PageCard
{
    public string Title { get; }
    public string Text { get; }
    public string? Route { get; }

    public PageCard(string title, string text, string? route = null)
    {
        Title = title;
        Text = text;
        Route = route;
    }
}

public sealed class PagePresentation : IPageProvider
{
    public string Title { get; }
    public IReadOnlyList<PageCard> Cards { get; }

    public PagePresentation(string title, IEnumerable<PageCard> cards)
    {
        Title = title;
        Cards = Array.AsReadOnly(cards.ToArray());
    }
}
