using System.Collections.Immutable;
using Statewalk.Seams;

namespace Queues;

/// <summary>
/// A queue nobody locks. One party, the queue's own thread (<see cref="Run"/>), keeps the books, and the others send it letters: here is
/// an item, I want one, I am done with it, I died. An item is delivered to one consumer at a time and consumed when that one acknowledges it.
/// <para>
/// Room is handed out as letters too. A producer takes one before it sends, and the consumer gives it back with its acknowledgement, so
/// an item on its way still takes room: should its consumer die, it can go back into the line.
/// </para>
/// </summary>
public sealed class MessageQueue : IQueue
{
    private readonly record struct Room;

    private readonly Fault _fault;
    private readonly Mailbox<Room> _room = new();
    private readonly Mailbox<Letter> _post = new();
    private volatile Books _books;

    public MessageQueue(int capacity, Fault fault = Fault.None)
    {
        _fault = fault;
        _books = new Books([], ImmutableDictionary<Item, Consumer>.Empty, [], fault);
        for (var i = 0; i < capacity; i++) _room.Post(new Room());
    }

    public void Put(Item item, CancellationToken stop = default)
    {
        Seams.At("messages.send");
        if (_room.Letters.Count == 0) Seams.At("messages.no-room");
        _room.Take(stop);
        _post.Post(new Sent(item));
    }

    public Item Take(CancellationToken stop = default) => new Consumer(this).Take(_ => { }, stop);

    /// <summary>The queue's own thread, until it is stopped.</summary>
    public void Run(CancellationToken stop)
    {
        while (true)
        {
            Seams.At("messages.read");
            _books = _books.After(_post.Take(stop));
            while (_books.Next() is not null)
            {
                Seams.At("messages.deliver");
                // What has come in meanwhile counts too.
                while (_post.TryTake(out var letter)) _books = _books.After(letter);
                if (_books.Next() is not var (item, consumer)) break;
                _books = _books.Delivered(item, consumer);
                consumer.Mail.Post(item);
            }
        }
    }

    /// <summary>Whether letters lie in the queue's post that its thread has not read.</summary>
    public bool HasPost => _post.Letters.Count > 0;

    private Books AfterPost(Books books) => _post.Letters.Aggregate(books, (b, letter) => b.After(letter));

    /// <summary>What the queue delivers next, and to whom, once it has read its post; null when it has nothing to deliver.</summary>
    public (Item Item, Consumer To)? NextDelivery => AfterPost(_books).Next();

    /// <summary>
    /// The books as they are once the letters in the post are read. The queue is busy unless its thread waits for a letter, and has not
    /// written in the books while we looked.
    /// </summary>
    public QueueView Look()
    {
        var now = _books;
        var books = AfterPost(now);
        var busy = _post.Waiting == 0 || !ReferenceEquals(now, _books);
        return new([.. books.Line], [.. books.Out.Keys], _room.Waiting + books.Asking.Count(), busy);
    }

    /// <summary>Somebody who takes items, one at a time.</summary>
    public sealed class Consumer(MessageQueue queue)
    {
        internal Mailbox<Item> Mail { get; } = new();

        /// <summary>The item that lies in its mailbox, or null.</summary>
        public Item? Delivered => Mail.Letters is [var item, ..] ? item : null;

        /// <summary>
        /// Asks for an item, works with it and acknowledges it. When <paramref name="work"/> throws, the consumer has died as far as the
        /// queue can tell, and somebody else gets the item: so what the work did may be done again, but the item is consumed once.
        /// </summary>
        public Item Take(Action<Item> work, CancellationToken stop = default)
        {
            Seams.At("messages.ask");
            queue._post.Post(new Asked(this));
            Seams.At("messages.asked");
            var item = Mail.Take(stop);
            try
            {
                work(item);
            }
            catch
            {
                queue._post.Post(new Died(this));
                throw;
            }
            queue._post.Post(new Acknowledged(item));
            queue._room.Post(new Room());
            return item;
        }
    }

    private abstract record Letter;

    private sealed record Sent(Item Item) : Letter;

    private sealed record Asked(Consumer Consumer) : Letter;

    private sealed record Acknowledged(Item Item) : Letter;

    private sealed record Died(Consumer Consumer) : Letter;

    /// <summary>What the queue knows: the items in line, those given out and to whom, and who asked for one.</summary>
    private sealed record Books(ImmutableList<Item> Line, ImmutableDictionary<Item, Consumer> Out, ImmutableQueue<Consumer> Asking, Fault Fault)
    {
        public Books After(Letter letter) => letter switch
        {
            Sent(var item) => this with { Line = Line.Add(item) },
            Asked(var consumer) => this with { Asking = Asking.Enqueue(consumer) },
            Acknowledged(var item) => this with { Out = Out.Remove(item) },
            Died(var consumer) => GiveBack(consumer),
            _ => throw new InvalidOperationException($"no such letter: {letter}"),
        };

        private Books GiveBack(Consumer consumer)
        {
            var items = Out.Where(o => o.Value == consumer).Select(o => o.Key).ToList();
            return this with { Out = Out.RemoveRange(items), Line = Fault == Fault.LostWithItsConsumer ? Line : Line.InsertRange(0, items) };
        }

        public Books Delivered(Item item, Consumer consumer) => this with { Line = Line.Remove(item), Out = Out.SetItem(item, consumer), Asking = Asking.Dequeue() };

        /// <summary>
        /// What to deliver now, and to whom: the first item in line to the first who asked. While an earlier item of the same producer is
        /// out it waits, or two consumers could finish them in the wrong order.
        /// </summary>
        public (Item, Consumer)? Next()
        {
            if (Asking.IsEmpty) return null;
            if (Line is [var first, ..] && Out.Keys.All(o => o.Producer != first.Producer)) return (first, Asking.Peek());
            if (Fault == Fault.DeliveredTwice && !Out.IsEmpty) return (Out.Keys.First(), Asking.Peek());
            return null;
        }
    }
}
