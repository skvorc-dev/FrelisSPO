# Built-in user onboarding with SQLite

From the repository root, run:

```sh
dotnet run --project samples/SpoExample.Onboarding
```

The sample creates a temporary SQLite database, seeds the code-defined administrator role,
and creates the first active user in a system ObjectSpace with an audit reason. It requires
password replacement and assigns the administrative role in each company. The sample
completes the mandatory password replacement, checks both companies through the stored grants,
prints the result, and removes the database.
