# Why I Refactored Quote into a Rich Domain Model

Before refactoring, the Quote entity contained public properties, while validation was handled inside the API endpoint. Other parts of the application could create invalid quotes without following these rules.

I moved validation into the Quote.Create factory method. It validates author and text lengths and returns either a valid quote or domain errors. Private accessors and private init protect the quote from unwanted changes after creation.

One possible bug in the previous model was that a background service could create a quote with empty text and save it directly to the database. The rich model prevents this during normal object creation.

I implemented soft deletion to preserve database records and used an EF Core query filter to hide deleted quotes from normal queries.

While reviewing Claude's implementation, I identified that the read-only error collection could still be modified through casting. I requested a read-only wrapper and a regression test.

Reviewing soft deletion, I noticed two simultaneous DELETE requests can both return 204. The final state is the same, so I documented it in the README instead of adding a concurrency token.

This exercise helped me understand encapsulation, domain invariants and aggregate boundaries. I also learned that reviewing AI-generated code and verifying its behaviour through tests are essential software development practices.