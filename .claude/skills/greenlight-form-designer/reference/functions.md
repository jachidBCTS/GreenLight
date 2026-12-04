# Formula functions

Generated from the app's function list (`FormDesignerSkillTests`). Names are not case-sensitive.

## Date

| Function | What it does |
|---|---|
| `DATE(year, month, day)` | Builds a date. |
| `DATEADD(date, amount, unit)` | Adds days (default), weekdays (school days, skipping closed days), weeks, months or years to a date. Blank date gives blank. |
| `DATEDIFF(start, end, unit)` | Whole days (default), weekdays, weeks, months, years or hours from start to end. Blank when either date is blank. |
| `DAY(date)` | The day of the month. |
| `ISSCHOOLDAY(date)` | True when the date is a weekday the school is open. |
| `MONTH(date)` | The month number (1–12). |
| `NOW()` | The current date and time. |
| `SCHOOLYEAR(date)` | School year for a date (July–June), e.g. "2026-2027". Uses today when no date is given. |
| `TODAY()` | Today's date. |
| `WEEKDAY(date)` | Day name, e.g. "Monday". |
| `WEEKDAYS(start, end)` | Number of school days (Monday–Friday, minus days the school calendar marks closed) from start to end, counting both. |
| `YEAR(date)` | The year of a date. |

## Lists

| Function | What it does |
|---|---|
| `COUNTIF(list, value)` | How many items in the list equal the value, e.g. COUNTIF(items.category, "Software"). |
| `FIRST(list)` | First item of a list. |
| `LAST(list)` | Last item of a list. |
| `SUMIF(matchList, value, sumList)` | Adds numbers from sumList where the same row of matchList equals the value. |
| `UNIQUE(list)` | Removes duplicates and blanks from a list. |

## Logic

| Function | What it does |
|---|---|
| `AND(a, b, …)` | True when every value is true. |
| `COALESCE(a, b, …)` | Returns the first value that is not empty. |
| `IF(condition, then, else)` | Returns one value when the condition is true and another when it is false. |
| `IFS(cond1, value1, cond2, value2, …, fallback)` | Returns the value for the first condition that is true. A final unpaired value is the fallback. |
| `IN(value, option1, option2, …)` | True when the value equals any of the options (a list also works). |
| `ISBLANK(value)` | True when the value is empty. |
| `ISNUMBER(value)` | True when the value is a number or numeric text. |
| `NOT(value)` | Flips true to false and false to true. |
| `OR(a, b, …)` | True when at least one value is true. |
| `SWITCH(value, match1, result1, …, fallback)` | Compares a value against each match and returns the paired result. |

## Math

| Function | What it does |
|---|---|
| `ABS(number)` | Removes the sign from a number. |
| `AVG(a, b, …)` | Average of the numbers, ignoring blanks. |
| `CEILING(number)` | Rounds up to the next whole number. |
| `COUNT(list)` | How many non-empty values. COUNT(items) counts table rows. |
| `FLOOR(number)` | Rounds down to the previous whole number. |
| `MAX(a, b, …)` | Largest number. |
| `MIN(a, b, …)` | Smallest number. |
| `MOD(number, divisor)` | Remainder after division. |
| `NUMBER(value)` | Converts text such as "12.50" to a number. |
| `PERCENT(part, whole, places)` | Part as a percentage of whole (0 when whole is 0). |
| `POWER(number, exponent)` | Raises a number to a power. |
| `ROUND(number, places)` | Rounds to the given decimal places (halves round up). |
| `ROUNDDOWN(number, places)` | Rounds toward zero. |
| `ROUNDUP(number, places)` | Rounds away from zero. |
| `SQRT(number)` | Square root. |
| `SUM(a, b, …)` | Adds numbers. Give it a table column, e.g. SUM(items.total). |

## Text

| Function | What it does |
|---|---|
| `CONCAT(a, b, …)` | Joins values into one piece of text. |
| `CONTAINS(text or list, value)` | True when the text contains the value, or the list (e.g. a multi-select) includes it. |
| `ENDSWITH(text, suffix)` | True when the text ends with the suffix. |
| `INITIALS(student, …)` | Initials, e.g. INITIALS(student) → R.J. Several students give “R.J., A.B. and C.D.”. |
| `JOIN(list, separator)` | Joins a list with a separator, skipping blanks. |
| `LEFT(text, count)` | First characters of the text. |
| `LEN(text)` | Number of characters (or items in a list). |
| `LOWER(text)` | lower case. |
| `MATCHES(text, pattern)` | True when the text matches a regular expression, e.g. MATCHES(id, "^[0-9]{6}$"). |
| `MID(text, start, count)` | Characters from the middle; start is 1 for the first character. |
| `REPLACE(text, find, replacement)` | Replaces every occurrence of find. |
| `RIGHT(text, count)` | Last characters of the text. |
| `STARTSWITH(text, prefix)` | True when the text begins with the prefix. |
| `TEXT(value, format)` | Formats a number or date, e.g. TEXT(total, "C2") → $1,234.50 or TEXT(date, "MMM d, yyyy"). |
| `TRIM(text)` | Removes spaces from both ends. |
| `UPPER(text)` | UPPER CASE. |
