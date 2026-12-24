# Level 1 heading

A sample that uses every color a theme has. Body text looks the same in every theme, with
**bold text**, *italic text*, ==highlighted text==, `inline code`, a [link](https://example.com)
and a footnote.[^1]

## Level 2 heading

- A bullet
- Another bullet

1. A numbered item
2. Another numbered item

- [x] A finished task
- [ ] A task still to do

### Level 3 heading

> A quote, with a little text in it.

#### Level 4 heading

> [!NOTE]
> A note, with a [link](https://example.com).

> [!TIP]
> A tip.

> [!IMPORTANT]
> Something important.

> [!WARNING]
> A warning.

> [!CAUTION]
> A caution.

##### Level 5 heading

| Item | Amount | Note |
|:--|--:|:--|
| First | 10 | Plain row |
| Second | 20 | Striped row |
| Third | 30 | Plain row |
| Fourth | 40 | Striped row |

###### Level 6 heading

Authors can also color their own words: <span class="mq-red">red</span>,
<span class="mq-blue">blue</span> and <span class="mq-bg-yellow">a yellow background</span>.

---

## Code

```csharp
// A comment
public sealed class Order(int id)
{
    public string Describe(decimal total) => $"Order {id}: {total * 1.2m}";
}
```

```java
@Override
public int hashCode() {
    return 31 * id;
}
```

```bash
name="World"
echo "Hello, $name"
```

```html
<p class="intro">Hello</p>
```

```json
{ "name": "Marqora", "size": 12 }
```

```diff
+ An added line
- A removed line
```

## Diagrams

```mermaid
flowchart LR
  A[Start] -->|goes to| B{Choose}
  subgraph Group
    B --> C[One]
    B --> D[Two]
  end
```

```mermaid
sequenceDiagram
  participant A as Reader
  participant B as Marqora
  A->>B: Open a file
  Note over A,B: A note
  B-->>A: Show the preview
```

[^1]: The footnote's text.
